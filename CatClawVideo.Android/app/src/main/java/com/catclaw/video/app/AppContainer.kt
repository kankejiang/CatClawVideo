package com.catclaw.video.app

import android.content.Context
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.exoplayer.ExoPlayer
import com.catclaw.video.data.push.PushLineOption
import com.catclaw.video.data.push.PushWebRules
import com.catclaw.video.data.push.SubscriptionPushResult
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.diagnostic.AppLog
import com.catclaw.video.data.diagnostic.BootTrace
import com.catclaw.video.data.model.ParseRule
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.provider.MacCmsProvider
import com.catclaw.video.data.provider.SpiderJarRuntime
import com.catclaw.video.data.provider.VodRepository
import com.catclaw.video.data.subscription.LocalCatBundleStore
import com.catclaw.video.data.subscription.LocalImportKind
import com.catclaw.video.data.subscription.LocalImportedSubscription
import com.catclaw.video.data.subscription.LocalZipImportResult
import com.catclaw.video.data.subscription.LocalZipImporter
import com.catclaw.video.data.subscription.LocalSubscriptionStore
import com.catclaw.video.data.subscription.LocalZipReader
import com.catclaw.video.data.subscription.PythonSource
import com.catclaw.video.data.subscription.PythonSourceStore
import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.subscription.SubscriptionRef
import com.catclaw.video.data.subscription.TvBoxConfigParser
import com.google.gson.JsonObject
import com.google.gson.JsonArray
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.delay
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
/**
 * 一次「跳到搜索页并立即搜索」的请求。
 *
 * <p>带 [id] 是为了让搜索页能区分同名的重复请求（否则连点两次同一部片不会触发）。</p>
 */
data class SearchRequest(
    val keyword: String,
    val id: Long = System.nanoTime(),
)

/**
 * 手机推送事件（对应 TVBox `PushReceiver` 收到的 push:// 广播）。
 *
 * <p>带 [id] 是为了让连推同一个地址也能区分：StateFlow 对相等的值不会重复发射。</p>
 */
sealed interface PushEvent {
    val id: Long

    /** 推送视频地址（直链或网页播放页），电视端直接起播。 */
    data class Play(
        val url: String,
        val title: String,
        override val id: Long = System.nanoTime(),
    ) : PushEvent

    /** 推送片名，电视端跳到搜索页立即搜索。 */
    data class Search(
        val keyword: String,
        override val id: Long = System.nanoTime(),
    ) : PushEvent

    /** 远程换订阅（TVBox `/action?do=api`）。 */
    data class Config(
        val url: String,
        override val id: Long = System.nanoTime(),
    ) : PushEvent

    /** 远程设置直播源（TVBox `/action?do=liveApi`）。 */
    data class LiveApi(
        val url: String,
        override val id: Long = System.nanoTime(),
    ) : PushEvent

    /** 远程设置弹幕接口（TVBox `/action?do=danmuApi`）。 */
    data class DanmuApi(
        val url: String,
        override val id: Long = System.nanoTime(),
    ) : PushEvent
}

/** 待直播页处理的远程直播源（与搜索一样需要先切标签）。 */
data class LiveApiRequest(
    val url: String,
    val id: Long = System.nanoTime(),
)

/** 首页某个「站点 + 分类 + 筛选」已加载的列表快照（内存 LRU 缓存，切回时秒开）。 */
data class HomeListSnapshot(
    val items: List<VodItem>,
    val page: Int,
    val hasMore: Boolean,
    val savedAtMs: Long = SystemClock.elapsedRealtime(),
)

/**
 * 详情页内嵌预览 ↔ 全屏播放页的双向「播放器交接」。
 *
 * <p>点全屏只是换一套控制层，**不该重新解析线路、重新起播**；从全屏按返回同理，
 * 应把正在播的同一个 ExoPlayer 交回详情内嵌预览，而不是释放后重新解析、建播放器、seek。
 * 交接携带已解析的请求、线路/集下标、播放位置与意图、画面比例；任一项对不上就回退重建，
 * 匹配时同一条流不重开，声音和画面保持连续。</p>
 */
data class PlayerHandoff(
    val player: ExoPlayer,
    /** 已解析好的播放请求（含 header / referer / HLS 判定结果），全屏页直接复用。 */
    val request: PlayRequest,
    val sourceKey: String,
    val itemId: String,
    /** 线路下标：条目 + 线路 + 剧集三者都对得上才允许接管。 */
    val sourceIndex: Int,
    val episodeIndex: Int,
    /** 交接瞬间的播放位置（毫秒）。 */
    val positionMs: Long,
    /**
     * 交接瞬间的播放意图（源播放器的 `playWhenReady`）。
     *
     * <p>缓冲中但用户没暂停时也是 true —— 全屏页据此决定要不要自动续播。</p>
     */
    val playing: Boolean,
    /** 画面比例是 PlayerView 级状态（不跟着 ExoPlayer 走），反向交接给内嵌预览时也要带上。 */
    val resizeMode: Int = androidx.media3.ui.AspectRatioFrameLayout.RESIZE_MODE_FIT,
    /** 交接时间戳：超时没被消费就丢弃，避免播放器泄漏。 */
    val createdAtMs: Long = SystemClock.elapsedRealtime(),
)

/** 交接有效期：导航到播放页是一瞬间的事，超过这个时间说明没被消费。 */
private const val PLAYER_HANDOFF_TTL_MS = 10_000L

/** 全屏返回详情时详情页可能从骨架屏恢复（命中详情缓存通常一帧），给足接管窗口。 */
private const val PLAYER_RETURN_TTL_MS = 30_000L

/** 当前播放信息，对应 TVBox `RemoteServer /media` 的返回字段。 */
data class MediaInfo(
    val title: String,
    val artist: String,
    val artwork: String,
    val url: String,
    val positionMs: Long,
    val durationMs: Long,
    val playing: Boolean,
    val buffering: Boolean,
    val speed: Float,
)

class AppContainer(context: Context) {

    /** 应用上下文：只用于轻量本地偏好（直播源同步等），不持有 Activity。 */
    private val appContext: Context = context.applicationContext

    val db: VideoDatabase = VideoDatabase.get(context)
    val repo: VodRepository = VodRepository(context)

    /** 收藏/历史影片的更新提醒（启动自动扫描 + 角标计数）。 */
    val videoUpdates: com.catclaw.video.data.update.VideoUpdateTracker by lazy {
        com.catclaw.video.data.update.VideoUpdateTracker(appContext, db, repo) { _sites.value }
    }

    /** 本地代理（爬虫 /proxy 回调、网盘配置页、防盗链取流都依赖它）。 */
    val proxy: com.catclaw.video.data.provider.LocalProxyServer =
        com.catclaw.video.data.provider.LocalProxyServer(repo.spiderRuntime)

    init {
        // 诊断日志出口：站点/爬虫/代理/弹幕日志统一走 AppLog（DEBUG 级别），
        // 设置页打开「诊断日志」后才会真正落盘，否则只进 logcat 与内存环形缓冲。
        VodRepository.logger = { AppLog.d("Provider", it) }
        proxy.logger = { AppLog.d("Proxy", it) }
        com.catclaw.video.data.danmaku.DanmakuSource.logger = { AppLog.d("Danmaku", it) }
    }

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

    /** 本地 Python 脚本源独立列表（与订阅分开管理，可同时启用多个）。 */
    private val _pythonSources = MutableStateFlow<List<PythonSource>>(emptyList())
    val pythonSources: StateFlow<List<PythonSource>> = _pythonSources.asStateFlow()

    /** 当前订阅解析出的基础站点；最终对外的 [sites] = 基础站点 + 已启用的 Python 脚本站点。 */
    @Volatile
    private var baseSites: List<VodSite> = emptyList()
    private val sitesMergeLock = Any()

    /** 豆瓣热门 / 外部入口发起的搜索请求；搜索页消费后清空。 */
    private val _pendingSearch = MutableStateFlow<SearchRequest?>(null)
    val pendingSearch: StateFlow<SearchRequest?> = _pendingSearch.asStateFlow()

    fun requestSearch(keyword: String) {
        val q = keyword.trim()
        if (q.isNotEmpty()) _pendingSearch.value = SearchRequest(q)
    }

    fun consumeSearch(id: Long) {
        if (_pendingSearch.value?.id == id) _pendingSearch.value = null
    }

    // ── 手机推送（局域网 HTTP 服务） ─────────────────────────────

    private val _pushEvents = MutableStateFlow<PushEvent?>(null)
    val pushEvents: StateFlow<PushEvent?> = _pushEvents.asStateFlow()

    /** 推送页地址（未启动为 null）；设置页弹窗显示二维码用。 */
    private val _pushAddress = MutableStateFlow<String?>(null)
    val pushAddress: StateFlow<String?> = _pushAddress.asStateFlow()

    private val _pushStarting = MutableStateFlow(false)
    val pushStarting: StateFlow<Boolean> = _pushStarting.asStateFlow()

    /** 站点推送网页与静态资源只从 APK 自带 assets 读取，完全离线可用。 */
    private val pushPageHtml: String? by lazy { readPushAsset("push/index.html") }
    private val pushAssets: Map<String, String> by lazy {
        listOf("push.css", "push.js").mapNotNull { name ->
            readPushAsset("push/$name")?.let { name to it }
        }.toMap()
    }

    private fun readPushAsset(path: String): String? = runCatching {
        appContext.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() }
    }.getOrNull()

    fun pushPlay(url: String, title: String) {
        val u = url.trim()
        if (u.isNotEmpty()) _pushEvents.value = PushEvent.Play(u, title.trim())
    }

    fun pushSearch(keyword: String) {
        val q = keyword.trim()
        if (q.isNotEmpty()) _pushEvents.value = PushEvent.Search(q)
    }

    fun pushConfig(url: String) {
        val u = url.trim()
        if (u.isNotEmpty()) _pushEvents.value = PushEvent.Config(u)
    }

    fun pushLiveApi(url: String) {
        val u = url.trim()
        if (u.isNotEmpty()) _pushEvents.value = PushEvent.LiveApi(u)
    }

    fun pushDanmuApi(url: String) {
        val u = url.trim()
        _pushEvents.value = PushEvent.DanmuApi(u)
    }

    fun consumePush(id: Long) {
        if (_pushEvents.value?.id == id) _pushEvents.value = null
    }

    // 直播源远程推送：顶栏收事件后切到直播标签，直播页再消费
    private val _pendingLiveApi = MutableStateFlow<LiveApiRequest?>(null)
    val pendingLiveApi: StateFlow<LiveApiRequest?> = _pendingLiveApi.asStateFlow()

    fun requestLiveApi(url: String) {
        _pendingLiveApi.value = LiveApiRequest(url)
    }

    fun consumeLiveApi(id: Long) {
        if (_pendingLiveApi.value?.id == id) _pendingLiveApi.value = null
    }

    // ── 当前播放信息（RemoteServer /media） ─────────────────────

    private val _mediaInfo = MutableStateFlow<MediaInfo?>(null)

    fun updateMediaInfo(info: MediaInfo) {
        _mediaInfo.value = info
    }

    fun clearMediaInfo() {
        _mediaInfo.value = null
    }

    /** 组装 `/media` 的 JSON；字段与 TVBox 一致（state/speed/duration/position/url/title/artist/artwork）。 */
    fun mediaJson(): String {
        val m = _mediaInfo.value ?: return "{}"
        val state = when {
            m.buffering -> 1
            m.playing -> 3
            m.durationMs > 0 -> 2
            else -> -1
        }
        return com.google.gson.JsonObject().apply {
            addProperty("state", state)
            addProperty("speed", m.speed)
            addProperty("duration", m.durationMs)
            addProperty("position", m.positionMs)
            addProperty("url", m.url)
            addProperty("title", m.title)
            addProperty("artist", m.artist)
            addProperty("artwork", m.artwork)
        }.toString()
    }

    /** `/api/status`：电视当前订阅与站点信息（不返回订阅 URL，避免在局域网网页里无谓暴露）。 */
    fun pushStatusJson(): String {
        val allSites = _sites.value
        val activeSite = _currentSite.value
        val activeUrl = _activeSubscriptionUrl.value
        val savedName = _savedSubscriptions.value
            .firstOrNull { it.url == activeUrl }
            ?.name
            ?.takeIf { it.isNotBlank() }
        val subscriptionName = savedName
            ?: activeSite?.subscriptionName?.takeIf { it.isNotBlank() }
            ?: ""
        return JsonObject().apply {
            addProperty(
                "subscriptionConfigured",
                !activeUrl.isNullOrBlank() && allSites.isNotEmpty(),
            )
            addProperty("subscription", subscriptionName)
            addProperty("siteTotal", allSites.size)
            addProperty("sitePlayable", allSites.count { it.playable })
            addProperty("activeSite", activeSite?.name.orEmpty())
        }.toString()
    }

    /**
     * 网页推送订阅的实际执行者：先探测多仓，需要时把线路列表交回网页选择；
     * 选定后调用与本地输入完全相同的 [loadSubscription]，保证行为一致。
     */
    suspend fun pushSubscription(
        rawUrl: String,
        displayName: String,
        lineIndex: Int?,
    ): SubscriptionPushResult {
        val url = PushWebRules.normalizeHttpUrl(rawUrl)
            ?: return SubscriptionPushResult.Failed("请输入有效的 http(s) 订阅地址")
        return try {
            if (lineIndex == null) {
                val lines = probeLines(url)
                if (lines.isNotEmpty()) {
                    return SubscriptionPushResult.ChooseLine(
                        lines.mapIndexed { index, line ->
                            PushLineOption(
                                index = index,
                                name = line.name.trim().ifBlank { "线路 ${index + 1}" },
                            )
                        }
                    )
                }
            }
            val index = (lineIndex ?: 0).coerceAtLeast(0)
            val name = displayName.trim().take(60).takeIf { it.isNotEmpty() }
            val result = loadSubscription(
                rawUrl = SubscriptionRef.withLine(url, index),
                lineIndex = index,
                displayName = name,
            )
            result.fold(
                onSuccess = { sites ->
                    val stored = _activeSubscriptionUrl.value
                    val loadedName = _savedSubscriptions.value
                        .firstOrNull { it.url == stored }
                        ?.name
                        ?.takeIf { it.isNotBlank() }
                        ?: sites.firstOrNull()?.subscriptionName?.takeIf { it.isNotBlank() }
                        ?: name
                        ?: "新订阅"
                    SubscriptionPushResult.Loaded(
                        subscriptionName = loadedName,
                        lineIndex = index,
                        total = sites.size,
                        playable = sites.count { it.playable },
                        activeSite = _currentSite.value?.name,
                        previewSites = sites.filter { it.playable }.take(6).map { it.name },
                    )
                },
                onFailure = { error ->
                    SubscriptionPushResult.Failed(
                        error.message?.takeIf { it.isNotBlank() }
                            ?: "订阅加载失败，请检查地址后重试",
                    )
                },
            )
        } catch (c: CancellationException) {
            throw c
        } catch (t: Throwable) {
            SubscriptionPushResult.Failed(
                t.message?.takeIf { it.isNotBlank() } ?: "订阅加载失败，请检查地址后重试",
            )
        }
    }

    /** 启动推送服务；端口被占时自动顺延。已在运行时只更新回调（Activity 重建）。 */
    fun startPushServer() {
        _pushStarting.value = true
        val listener = object : com.catclaw.video.data.push.PushServer.Listener {
            override fun onPush(url: String, title: String) = pushPlay(url, title)
            override fun onSearch(keyword: String) = pushSearch(keyword)
            override fun onConfig(url: String) = pushConfig(url)
            override fun onLiveApi(url: String) = pushLiveApi(url)
            override fun onDanmuApi(url: String) = pushDanmuApi(url)
            override fun mediaJson(): String = this@AppContainer.mediaJson()
            override fun pageHtml(): String? = pushPageHtml
            override fun webAsset(name: String): String? = pushAssets[name]
            override fun statusJson(): String = this@AppContainer.pushStatusJson()
            override suspend fun pushSubscription(
                rawUrl: String,
                displayName: String,
                lineIndex: Int?,
            ): SubscriptionPushResult =
                this@AppContainer.pushSubscription(rawUrl, displayName, lineIndex)
        }
        kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch {
            try {
                val addr = com.catclaw.video.data.push.PushServer.start(listener)
                _pushAddress.value = addr
            } catch (t: Throwable) {
                // 部分电视固件的网卡枚举/端口绑定会直接抛异常；这里必须兜住，
                // 否则扫码弹窗触发的后台协程异常会直接把整个进程带走。
                AppLog.e("PushServer", "推送服务启动失败", t)
            } finally {
                _pushStarting.value = false
            }
        }
    }

    fun stopPushServer() {
        com.catclaw.video.data.push.PushServer.stop()
        _pushAddress.value = null
        _pushStarting.value = false
    }

    /** 剧集缓存：详情页拉过一次后播放页直接用，避免二次请求。 */
    private val playSourceCache = mutableMapOf<String, List<com.catclaw.video.data.model.VodPlaySource>>()

    /** 详情缓存：线路 + 简介，回退到详情页时不必再请求一次。 */
    private val detailCache = mutableMapOf<String, com.catclaw.video.data.model.VodDetail>()

    /** 播放页待播参数（Compose 路由不适合传对象，用容器暂存）。 */
    var pendingPlay: com.catclaw.video.ui.PendingPlay? = null

    // ── 内嵌预览 → 全屏 的播放器交接 ─────────────────────────────
    // 同一时刻最多一条；详情页交出、播放页取走，中间不经过重新解析。

    @Volatile
    private var playerHandoff: PlayerHandoff? = null

    /** 全屏播放页 → 详情页内嵌预览的反向交接；与正向交接分开存，避免详情重建时互相覆盖。 */
    @Volatile
    private var playerReturnHandoff: PlayerHandoff? = null

    private fun clearPlayerReturn(except: ExoPlayer? = null) {
        val stale = playerReturnHandoff ?: return
        playerReturnHandoff = null
        if (stale.player !== except) {
            runCatching { stale.player.release() }
        }
    }

    /** 详情页把「正在播的播放器 + 解析结果」交给全屏页。未消费的旧交接在这里释放。 */
    fun offerPlayerHandoff(handoff: PlayerHandoff) {
        val stale = playerHandoff
        playerHandoff = handoff
        if (stale != null && stale.player !== handoff.player) {
            runCatching { stale.player.release() }
        }
        // 反向交接若还挂着同一个播放器（上次没被消费），正向交接会接管它，丢掉旧凭据即可。
        clearPlayerReturn(handoff.player)
    }

    /**
     * 播放页尝试接管详情页交过来的播放器。
     *
     * <p>只有条目 / 线路 / 剧集都对得上、且交接足够新才接管；对不上就地释放并返回 null，
     * 回退到常规解析流程 —— 宁可多解析一次，也不要让全屏页黑着屏等一个不对的播放器。</p>
     */
    fun consumePlayerHandoff(
        item: com.catclaw.video.data.model.VodItem,
        sourceIndex: Int,
        episodeIndex: Int,
    ): PlayerHandoff? {
        val handoff = playerHandoff ?: return null
        playerHandoff = null
        val fresh = SystemClock.elapsedRealtime() - handoff.createdAtMs < PLAYER_HANDOFF_TTL_MS
        val matches = fresh &&
            handoff.sourceKey == item.sourceKey &&
            handoff.itemId == item.id &&
            handoff.sourceIndex == sourceIndex &&
            handoff.episodeIndex == episodeIndex
        if (matches) return handoff
        runCatching { handoff.player.release() }
        return null
    }

    /**
     * 全屏播放页按返回时，把当前正在播的播放器连同解析结果交回详情页内嵌预览。
     * 旧的反向交接不能泄漏：换了一个播放器时先释放上一个。
     */
    fun offerPlayerReturn(handoff: PlayerHandoff) {
        val stale = playerReturnHandoff
        playerReturnHandoff = handoff
        if (stale != null && stale.player !== handoff.player) {
            runCatching { stale.player.release() }
        }
        // 正向交接只可能属于这个播放器的来路；若仍残留同播放器凭据，消费掉即可。
        val forward = playerHandoff
        if (forward != null && forward.player === handoff.player) {
            playerHandoff = null
        }
    }

    /** 只查看、不消费：详情页恢复选中集时先对齐 UI，真正把 ExoPlayer 绑到预览由内嵌播放器消费。 */
    fun peekPlayerReturn(item: com.catclaw.video.data.model.VodItem): PlayerHandoff? {
        val handoff = playerReturnHandoff ?: return null
        val fresh = SystemClock.elapsedRealtime() - handoff.createdAtMs < PLAYER_RETURN_TTL_MS
        val matches = fresh && handoff.sourceKey == item.sourceKey && handoff.itemId == item.id
        if (matches) return handoff
        playerReturnHandoff = null
        runCatching { handoff.player.release() }
        return null
    }

    /**
     * 内嵌预览消费全屏交回的播放器：条目、线路、剧集必须一致且交接仍新鲜。
     * 对不上就释放并回退常规解析，宁可重建也不要绑错视频。
     */
    fun consumePlayerReturn(
        item: com.catclaw.video.data.model.VodItem,
        sourceIndex: Int,
        episodeIndex: Int,
    ): PlayerHandoff? {
        val handoff = playerReturnHandoff ?: return null
        playerReturnHandoff = null
        val fresh = SystemClock.elapsedRealtime() - handoff.createdAtMs < PLAYER_RETURN_TTL_MS
        val matches = fresh &&
            handoff.sourceKey == item.sourceKey &&
            handoff.itemId == item.id &&
            handoff.sourceIndex == sourceIndex &&
            handoff.episodeIndex == episodeIndex
        if (matches) return handoff
        runCatching { handoff.player.release() }
        return null
    }

    /** 回退路径明确无法展示内嵌预览时，归还的播放器必须释放，避免无界面仍在后台出声。 */
    fun discardPlayerReturn(item: com.catclaw.video.data.model.VodItem? = null) {
        val pending = playerReturnHandoff ?: return
        if (item != null && (pending.sourceKey != item.sourceKey || pending.itemId != item.id)) return
        clearPlayerReturn()
    }

    /** 直播播放参数（频道名 + 播放地址）。 */
    var pendingLive: com.catclaw.video.ui.PendingLive? = null

    /**
     * 直播列表页会话：从播放页 / 其它 Tab 返回时恢复频道列表、选中源、分组、搜索与滚动位置，
     * 避免重新拉取 M3U 和「源回到第一个」。直播源选择本身另落 Prefs，进程重启也能恢复。
     */
    internal val liveSession: com.catclaw.video.ui.LiveSessionState = com.catclaw.video.ui.LiveSessionState()

    /**
     * 直播列表舞台的静音预览控制器：选中的频道在列表页静音自动预览，
     * 点进播放页时把同一个 ExoPlayer 交给 LivePlayerScreen，不重建播放器。
     */
    internal val livePreview: com.catclaw.video.ui.LivePreviewController = com.catclaw.video.ui.LivePreviewController()

    /**
     * 详情页待打开的条目。
     *
     * <p>路由只能带 sourceKey/id，回查索引在推荐/历史等路径上不一定命中，
     * 之前会退化成标题「影片详情」，播放页的弹幕搜索、历史记录也跟着用错标题。
     * 打开详情前把完整条目暂存到这里，路由优先取它。</p>
     */
    @Volatile
    var pendingDetail: com.catclaw.video.data.model.VodItem? = null
    /** 播放页失败后要求详情页打开跨源搜索：值为 `sourceKey#itemId`，由详情页消费。 */
    private val _pendingCrossSourceKey = MutableStateFlow<String?>(null)
    val pendingCrossSourceKey: StateFlow<String?> = _pendingCrossSourceKey.asStateFlow()

    fun requestCrossSourceRecovery(key: String) {
        _pendingCrossSourceKey.value = key
    }

    fun clearCrossSourceRecovery() {
        _pendingCrossSourceKey.value = null
    }

    /** 订阅顶层 `danmaku` 模板（含 {name}/{episode} 占位符）；空 = 该订阅无弹幕。 */
    @Volatile
    var danmakuTemplate: String? = null

    /** 订阅顶层 `parses` / `parse`：网页播放地址的 JSON 解析接口。 */
    @Volatile
    var parseRules: List<ParseRule> = emptyList()

    /** 订阅声明的 EPG 模板（直播节目单）；空 = 用内置默认接口。 */
    @Volatile
    var epgTemplate: String? = null

    /** 订阅声明的首页壁纸（直接图片地址）；空 = 纯色背景。 */
    @Volatile
    var wallpaper: String? = null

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

    /** 每次加载订阅递增；旧的启动恢复结果不能覆盖用户刚发起的新订阅。 */
    private val subscriptionLoadEpoch = java.util.concurrent.atomic.AtomicInteger(0)

    /** 调用方需持有 [sitesMergeLock]。合并顺序：订阅站点在前，已启用 Python 脚本站点在后。 */
    private fun publishEffectiveSitesLocked(): List<VodSite> {
        val pythonSites = _pythonSources.value
            .filter { it.enabled }
            .mapNotNull { runCatching { PythonSourceStore.toSite(it) }.getOrNull() }
        val seen = HashSet<String>()
        val merged = ArrayList<VodSite>(baseSites.size + pythonSites.size)
        for (site in baseSites + pythonSites) {
            if (seen.add(site.key)) merged.add(site)
        }
        _sites.value = merged
        return merged
    }

    /** 重新读盘并刷新可观察的 Python 列表与合并站点列表。 */
    private fun reloadPythonSources(): List<VodSite> = synchronized(sitesMergeLock) {
        _pythonSources.value = runCatching { PythonSourceStore.load(appContext.filesDir) }
            .getOrDefault(emptyList())
        publishEffectiveSitesLocked()
    }

    /**
     * 旧版本把独立 .py 包装成「单站订阅」和普通订阅混在一起，一次只能用一个。
     * 启动时把这些本地单站 Python 配置迁到独立列表并清出订阅表。
     */
    private fun migrateLegacyPythonSubscriptions(): Boolean {
        val rows = runCatching { db.listSubscriptionRows() }.getOrDefault(emptyList())
        var changed = false
        for (row in rows) {
            val source = legacyPythonSource(row) ?: continue
            PythonSourceStore.upsert(appContext.filesDir, source)
            runCatching { db.removeSubscription(row.url) }
            LocalSubscriptionStore.deleteOwnedCopy(appContext.filesDir, row.url)
            changed = true
        }
        return changed
    }

    private fun legacyPythonSource(row: VideoDatabase.SubscriptionRow): PythonSource? {
        if (!LocalSubscriptionStore.isLocalUrl(row.url)) return null
        val file = LocalSubscriptionStore.localFile(row.url) ?: return null
        val text = runCatching { file.readText(Charsets.UTF_8) }.getOrNull() ?: return null
        val root = runCatching { com.google.gson.JsonParser.parseString(text) }.getOrNull()
            ?.takeIf { it.isJsonObject }?.asJsonObject ?: return null
        val sites = root.getAsJsonArray("sites") ?: return null
        if (sites.size() != 1) return null
        val site = sites[0].takeIf { it.isJsonObject }?.asJsonObject ?: return null
        val type = runCatching { site.get("type")?.asInt }.getOrNull() ?: return null
        if (type != 3) return null
        val api = site.get("api")?.takeIf { it.isJsonPrimitive }?.asString.orEmpty().trim()
        if (!api.endsWith(".py", ignoreCase = true) && !api.contains(".py?", ignoreCase = true)) {
            return null
        }
        val path = if (LocalSubscriptionStore.isLocalUrl(api)) {
            LocalSubscriptionStore.localPath(api)
        } else {
            api
        } ?: return null
        if (!java.io.File(path).isFile) return null
        val key = site.get("key")?.takeIf { it.isJsonPrimitive }?.asString.orEmpty()
        val id = key.removePrefix("local_py_")
            .takeIf { key.startsWith("local_py_") && it.length in 4..24 }
            ?: LocalSubscriptionStore.sha256Hex(path.toByteArray()).take(10)
        val siteName = site.get("name")?.takeIf { it.isJsonPrimitive }?.asString.orEmpty()
        val name = row.name.ifBlank { siteName }
            .ifBlank { java.io.File(path).nameWithoutExtension }
            .take(60)
        return PythonSource(
            id = id,
            name = name,
            scriptPath = java.io.File(path).absolutePath,
            enabled = true,
            addedAt = System.currentTimeMillis(),
        )
    }

    /** Python 脚本启用/停用/删除后，若当前站点已不在列表里就换到第一个可用站点。 */
    private fun reconcileSelectionAfterPythonChange() {
        val merged = _sites.value
        val current = _currentSite.value
        if (current != null) {
            val match = merged.firstOrNull { it.key == current.key }
            if (match != null) {
                if (match.playable) {
                    if (match != current) _currentSite.value = match
                    return
                }
            }
        }
        val next = merged.firstOrNull { it.playable }
        if (next != null) {
            selectSiteAsync(next)
        } else {
            _currentSite.value = null
            _categories.value = emptyList()
            _error.value = null
        }
    }

    private fun restoreLastSubscription() {
        // 先把旧版混在订阅里的本地 Python 脚本迁到独立列表（迁移后订阅表只剩普通订阅）
        val migrated = runCatching { migrateLegacyPythonSubscriptions() }.getOrDefault(false)
        if (migrated || _pythonSources.value.isEmpty()) {
            reloadPythonSources()
        }
        // 上次加载订阅中途进程被杀：先跳过自动恢复，保证能进设置删除问题源。
        // 只跳过一次并清掉守卫；修好/删掉源后下次启动会正常恢复。
        val loadGuard = com.catclaw.video.data.prefs.Prefs.subscriptionLoadGuard(appContext)
        if (!loadGuard.isNullOrBlank()) {
            BootTrace.mark("subscription.restore.safe_mode", "guard=$loadGuard")
            com.catclaw.video.data.prefs.Prefs.clearSubscriptionLoadGuard(appContext, loadGuard)
            _loading.value = false
            val isCatSource = com.catclaw.video.data.provider.NodeCatRuntime.isCatSourceUrl(loadGuard)
            val is32Bit = runCatching { !android.os.Process.is64Bit() }.getOrDefault(false)
            // 32 位电视上猫源（Node）加载失败会把进程直接带走，普通订阅不会。
            // 这种情况单说「异常退出」没有指导意义，直接把可执行建议给到用户。
            _error.value = if (isCatSource && is32Bit) {
                "检测到上次加载猫源时进程被系统终止（本机为 32 位设备，猫源运行内存受限）。" +
                    "已跳过自动恢复；建议改用普通 TVBox / MacCMS 订阅，或在源配置里删除该猫源。" +
                    "如仍要尝试，请先清理后台应用释放内存后再手动加载。"
            } else {
                "检测到上次加载订阅时异常退出，已跳过自动恢复。请进入源配置切换或删除该订阅。"
            }
            AppLog.w("App", "订阅安全模式：$loadGuard")
            return
        }
        // 列表按 added_at DESC，第一条就是最近加载的那条
        val saved = runCatching { db.listSubscriptionRows() }.getOrDefault(emptyList())
        val latest = saved.firstOrNull()
        if (latest == null) {
            // 没有普通订阅时，只要启用了 Python 脚本源也能直接进入首页并自由切站
            val merged = synchronized(sitesMergeLock) { publishEffectiveSitesLocked() }
            val savedKey = com.catclaw.video.data.prefs.Prefs.siteKey(appContext)
            val target = merged.firstOrNull { it.playable && it.key == savedKey }
                ?: merged.firstOrNull { it.playable }
            if (target != null) selectSiteAsync(target)
            return
        }
        BootTrace.mark("subscription.restore.begin", "url=${latest.url.take(160)}")
        // 先置 loading：首页首帧就不会先闪一下「还没有片源」再跳成骨架
        _loading.value = true
        kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch {
            runCatching { loadSubscription(latest.url) }
                .onFailure {
                    // 用户启动了新订阅时旧恢复会以取消结束，不要覆盖新请求的状态。
                    if (it !is CancellationException) {
                        _error.value = "恢复上次订阅失败：${it.message}"
                    }
                }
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

    // ── 首页列表会话状态 ────────────────────────────────────────
    // Compose 导航在进入详情页时会销毁首页组合，普通 remember 全部丢失。
    // 这些状态放到容器里：返回详情页/切底部标签后能恢复原分类、已加载页与滚动位置，
    // 也不会因为重新组合而重复打站点接口（玩偶这类慢站点会因此频繁「加载失败」）。

    var homeSiteKey: String? = null
    /** 状态对象公开给首页直接 `by` 委托：组合销毁后值仍然在容器里。 */
    val homeCategoryIdState = mutableStateOf<String?>(null)
    var homeCategoryId by homeCategoryIdState
    val homeFiltersState = mutableStateOf<Map<String, Map<String, String>>>(emptyMap())
    var homeFilters by homeFiltersState
    val homeItemsState = mutableStateOf<List<VodItem>>(emptyList())
    var homeItems by homeItemsState
    val homePageState = mutableIntStateOf(1)
    var homePage by homePageState
    val homeHasMoreState = mutableStateOf(false)
    var homeHasMore by homeHasMoreState
    val homeScrollIndexState = mutableIntStateOf(0)
    var homeScrollIndex by homeScrollIndexState
    /** 站点 + 分类 + 筛选的指纹；命中时首页直接用缓存，不再请求。 */
    var homeCacheKey: String? = null
    /** 首页推荐位（homeVideoContent + homeContent.list），同样跨页面保留。 */
    val homeFeedState = mutableStateOf<List<VodItem>>(emptyList())
    var homeFeed by homeFeedState
    var homeFeedSiteKey: String? = null

    /**
     * 分类列表内存缓存（LRU，最多 12 个指纹，10 分钟有效）。
     *
     * <p>以前只有单个 [homeCacheKey]：切到别的分类再切回来就得重新打站点接口。
     * 现在按「站点 + 分类 + 筛选」缓存已加载的整页列表，切回看过的分类直接命中本地缓存，
     * 真正做到按需加载 + 回头秒开；切站 / 换订阅时统一清空。</p>
     */
    private val homeListCache = object : LinkedHashMap<String, HomeListSnapshot>(0, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, HomeListSnapshot>?): Boolean =
            size > 12
    }
    private val homeListCacheLock = Any()
    private val homeListCacheTtlMs = 10 * 60 * 1000L

    fun cachedHomeList(key: String): HomeListSnapshot? = synchronized(homeListCacheLock) {
        val entry = homeListCache[key] ?: return@synchronized null
        if (SystemClock.elapsedRealtime() - entry.savedAtMs > homeListCacheTtlMs) {
            homeListCache.remove(key)
            null
        } else {
            entry
        }
    }

    fun cacheHomeList(key: String, items: List<VodItem>, page: Int, hasMore: Boolean) {
        synchronized(homeListCacheLock) {
            homeListCache[key] = HomeListSnapshot(items, page, hasMore)
        }
    }

    /** 切站/换订阅时清空首页缓存。 */
    fun resetHomeState() {
        homeSiteKey = null
        homeCategoryId = null
        homeFilters = emptyMap()
        homeItems = emptyList()
        homePage = 1
        homeHasMore = false
        homeScrollIndex = 0
        homeCacheKey = null
        homeFeed = emptyList()
        homeFeedSiteKey = null
        synchronized(homeListCacheLock) { homeListCache.clear() }
    }

    fun findItem(sourceKey: String, itemId: String): VodItem? = itemIndex["$sourceKey#$itemId"]

    val playableSites: List<VodSite> get() = _sites.value.filter { it.playable }

    // ── 订阅 ────────────────────────────────────────────────────

    /**
     * 加载一条订阅并解析成站点列表。支持多仓递归（`urls` → 选线 → 再加载）。
     *
     * @param lineIndex 多仓线路下标；传 -1 表示「用地址里 `#line=N` 声明的值」
     */
    suspend fun loadSubscription(
        rawUrl: String,
        lineIndex: Int = -1,
        displayName: String? = null,
    ): Result<List<VodSite>> =
        withContext(Dispatchers.IO) {
            val epoch = subscriptionLoadEpoch.incrementAndGet()
            // 换订阅：首页旧分类/列表全部作废，避免新订阅首屏还挂着上一个订阅的内容
            resetHomeState()
            _loading.value = true
            _error.value = null
            val loadGuard = rawUrl
            com.catclaw.video.data.prefs.Prefs
                .setSubscriptionLoadGuard(appContext, loadGuard)
            try {
                BootTrace.mark("subscription.load.begin", "url=${rawUrl.take(160)} line=$lineIndex")
                val ref = SubscriptionRef.parse(rawUrl)
                val index = if (lineIndex >= 0) lineIndex else ref.lineIndex
                val result = loadSubscriptionInternal(ref.url, index, depth = 0)
                if (epoch != subscriptionLoadEpoch.get()) {
                    // 用户已经点了另一条订阅（或扫码推送了新的源），本次启动恢复作废。
                    return@withContext Result.failure(CancellationException("订阅加载已被新的请求取代"))
                }
                BootTrace.mark("subscription.load.result", "success=${result.isSuccess} sites=${result.getOrNull()?.size ?: -1}")
                result.fold(
                    onSuccess = { sites ->
                        synchronized(sitesMergeLock) {
                            baseSites = sites
                            publishEffectiveSitesLocked()
                        }
                        // 先落库并广播：站点分类可能很慢，保存状态不该跟着等
                        val stored = SubscriptionRef.withLine(ref.url, index)
                        val storedName = displayName?.trim()?.take(60)?.takeIf { it.isNotEmpty() }
                            ?: db.subscriptionName(stored)?.takeIf { it.isNotBlank() }
                            ?: sites.firstOrNull()?.subscriptionName?.takeIf { it.isNotBlank() }
                            ?: ref.url
                        db.addSubscription(
                            stored,
                            storedName,
                        )
                        _activeSubscriptionUrl.value = stored
                        refreshSavedSubscriptions()
                        // 再拉分类（首页依赖它出内容）
                        // 恢复上次选中的站点；找不到（换订阅/站点下线）再退回第一个可用
                        // 目标从「订阅 + 已启用 Python 脚本」的完整站点列表里找，切站不受订阅边界限制
                        val mergedSites = _sites.value
                        val savedKey = com.catclaw.video.data.prefs.Prefs.siteKey(appContext)
                        val target = mergedSites.firstOrNull { it.playable && it.key == savedKey }
                            ?: mergedSites.firstOrNull { it.playable }
                        target?.let { selectSite(it) }
                        Result.success(sites)
                    },
                    onFailure = { e ->
                        _error.value = e.message
                        Result.failure(e)
                    }
                )
                if (result.isSuccess) {
                    // 给首页/站点加载留观察窗；期间进程被杀，下次启动进入安全模式
                    CoroutineScope(Dispatchers.IO).launch {
                        delay(8000)
                        com.catclaw.video.data.prefs.Prefs
                            .clearSubscriptionLoadGuard(appContext, loadGuard)
                    }
                } else {
                    com.catclaw.video.data.prefs.Prefs
                        .clearSubscriptionLoadGuard(appContext, loadGuard)
                }
                result
            } finally {
                if (epoch == subscriptionLoadEpoch.get()) {
                    _loading.value = false
                }
            }
        }

    private suspend fun loadSubscriptionInternal(
        url: String,
        lineIndex: Int,
        depth: Int,
    ): Result<List<VodSite>> {
        if (depth > 3) return Result.failure(IllegalStateException("多仓嵌套超过 3 层"))

        val catSource = com.catclaw.video.data.provider.NodeCatRuntime.isCatSourceUrl(url)
        val local = !catSource && SubscriptionDecoder.isLocalUrl(url)
        BootTrace.mark(
            "subscription.internal.begin",
            "depth=$depth cat=$catSource local=$local url=${url.take(160)}",
        )
        val decoded: String = when {
            // 本地导入的订阅（file://…）：读应用私有目录里的副本，不发网络请求
            local -> when (val r = SubscriptionDecoder.fetchLocal(url)) {
                is SubscriptionDecoder.Result.Ok -> r.text
                is SubscriptionDecoder.Result.Fail -> return Result.failure(IllegalStateException(r.message))
            }
            catSource -> {
                try {
                    BootTrace.mark("subscription.node_config.begin", "url=${url.take(160)}")
                    val nodeConfig = com.catclaw.video.data.provider.NodeCatRuntime.loadConfigJson(appContext, url)
                    BootTrace.mark("subscription.node_config.ok")
                    nodeConfig
                } catch (t: Throwable) {
                    BootTrace.mark("subscription.node_config.error", "${t.javaClass.simpleName}: ${t.message}")
                    return Result.failure(IllegalStateException("猫源导入失败：${t.message}", t))
                }
            }
            else -> when (val r = SubscriptionDecoder.fetch(url)) {
                is SubscriptionDecoder.Result.Ok -> r.text
                is SubscriptionDecoder.Result.Fail -> return Result.failure(IllegalStateException(r.message))
            }
        }

        // 本地文件没有「订阅目录」和 host：baseUrl 留空（相对路径不解析），host 用「本地订阅」
        val baseUrl = if (local || LocalCatBundleStore.isUrl(url)) {
            ""
        } else {
            url.substringBeforeLast('/', "").let { if (it.isEmpty()) url else "$it/" }
        }
        val host: String = when {
            local -> "本地订阅"
            LocalCatBundleStore.isUrl(url) -> "本地猫源"
            else -> runCatching { java.net.URI(url).host }.getOrNull() ?: url
        }

        return when (val parsed = TvBoxConfigParser.parse(decoded, host, baseUrl, depth, lineIndex)) {
            is TvBoxConfigParser.LoadResult.Sites -> {
                BootTrace.mark("subscription.parse.ok", "host=$host sites=${parsed.sites.size} chars=${decoded.length}")
                // 把订阅声明的 VIP 解析器 flags 下发给爬虫运行时
                // （playerContent 第三参；缺了它很多网盘/VIP 源返回空）
                repo.spiderRuntime.vipParseFlags = parsed.vipFlags
                // Python 源依赖别名（getDependence）需要整份配置里的 api->ext 映射
                runCatching {
                    com.undcover.freedom.pyramid.PythonLoader.getInstance().setConfig(decoded)
                }
                // 弹幕模板：订阅顶层 danmaku（Replace 见 DanmakuSource.load）
                danmakuTemplate = parsed.danmakuUrl
                // 解析接口：网页播放地址优先走订阅声明的 JSON 解析
                parseRules = parsed.parseRules
                // 直播 EPG 模板（节目单）
                epgTemplate = parsed.epgUrls.firstOrNull()
                // 首页壁纸
                wallpaper = parsed.wallpaper
                // 订阅自带直播源：直接同步到直播页，用户不必再手动粘贴一遍
                parsed.liveUrls.forEach { com.catclaw.video.data.prefs.Prefs.addLiveUrl(appContext, it) }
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

    /**
     * 导入本地订阅文件（系统文件选择器返回的 `content://` / `file://` 地址）：
     * 读字节 → 按订阅规则解码并校验能解析出站点或多仓线路 → 复制到应用私有目录，
     * 返回可长期保存的 `file://` 订阅地址与建议名称。后续加载走与网络订阅相同的 [loadSubscription]。
     */
    suspend fun importLocalSubscription(
        uri: android.net.Uri,
        displayNameOverride: String? = null,
    ): Result<LocalImportedSubscription> =
        withContext(Dispatchers.IO) {
            val importGuard = "import:$uri"
            com.catclaw.video.data.prefs.Prefs
                .setSubscriptionLoadGuard(appContext, importGuard)
            try {
                val zipLimits = LocalZipImporter.limits(appContext)
                val bytes = appContext.contentResolver.openInputStream(uri)?.use { input ->
                    val out = java.io.ByteArrayOutputStream()
                    val buf = ByteArray(16 * 1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        out.write(buf, 0, n)
                        if (out.size() > zipLimits.maxArchiveBytes) {
                            return@withContext Result.failure(
                                IllegalStateException(
                                    "文件过大（超过 ${zipLimits.maxArchiveBytes / 1024 / 1024} MB），低内存电视无法安全导入"
                                )
                            )
                        }
                    }
                    out.toByteArray()
                } ?: return@withContext Result.failure(IllegalStateException("无法读取所选文件"))
                if (bytes.isEmpty()) {
                    return@withContext Result.failure(IllegalStateException("所选文件是空的"))
                }

                val originalName = displayNameOverride ?: queryFileDisplayName(uri)
                val displayName = LocalSubscriptionStore.displayName(originalName)
                // zip 智能识别：猫源 bundle（index.js）落私有目录；TVBox/影视仓配置 zip 抽内层配置
                if (LocalZipReader.isZip(bytes)) {
                    val zipResult = LocalZipImporter.import(
                        rootDir = java.io.File(appContext.filesDir, "node-runtime"),
                        bytes = bytes,
                        displayName = displayName,
                        limits = zipLimits,
                    )
                    when (zipResult) {
                        is LocalZipImportResult.CatBundle -> return@withContext Result.success(
                            LocalImportedSubscription(
                                url = zipResult.imported.url,
                                displayName = displayName,
                                kind = LocalImportKind.CatBundle,
                            )
                        )
                        is LocalZipImportResult.Subscription -> {
                            var lastError: String? = null
                            for (candidate in zipResult.candidates) {
                                val saved = saveLocalSubscription(candidate.bytes, displayName)
                                if (saved.isSuccess) {
                                    return@withContext Result.success(
                                        LocalImportedSubscription(
                                            url = LocalSubscriptionStore.toUrl(saved.getOrThrow()),
                                            displayName = displayName,
                                            kind = LocalImportKind.Subscription,
                                        )
                                    )
                                }
                                lastError = saved.exceptionOrNull()?.message ?: lastError
                            }
                            return@withContext Result.failure(
                                IllegalStateException(
                                    lastError ?: "压缩包里没有找到猫源 index.js 或 TVBox 订阅配置"
                                )
                            )
                        }
                        LocalZipImportResult.None -> return@withContext Result.failure(
                            IllegalStateException("压缩包里没有找到猫源 index.js 或 TVBox 订阅配置")
                        )
                    }
                }

                // 独立 Python 爬虫（TVBox hipy / .py）不再包装成订阅，进入独立的
                // Python 脚本源列表，默认启用并立即并入当前站点列表（可与其它脚本同时启用）。
                if (originalName?.endsWith(".py", ignoreCase = true) == true ||
                    looksLikePythonSource(bytes)
                ) {
                    val script = saveLocalPythonScript(bytes, displayName)
                    val source = PythonSourceStore.add(appContext.filesDir, script, displayName)
                    reloadPythonSources()
                    reconcileSelectionAfterPythonChange()
                    return@withContext Result.success(
                        LocalImportedSubscription(
                            url = "python:${source.id}",
                            displayName = source.name,
                            kind = LocalImportKind.PythonSource,
                        )
                    )
                }

                saveLocalSubscription(bytes, displayName).fold(
                    onSuccess = { file ->
                        Result.success(
                            LocalImportedSubscription(
                                url = LocalSubscriptionStore.toUrl(file),
                                displayName = displayName,
                            )
                        )
                    },
                    onFailure = { Result.failure(it) },
                )
            } catch (c: CancellationException) {
                throw c
            } catch (oom: OutOfMemoryError) {
                Result.failure(
                    IllegalStateException(
                        "包过大或设备内存不足，已停止导入。请换更小的源包，或清理内存后重试。"
                    )
                )
            } catch (t: Throwable) {
                Result.failure(IllegalStateException("导入失败：${t.message ?: t.javaClass.simpleName}"))
            } finally {
                // 进程被系统/原生 OOM 杀掉时 finally 不执行，守卫会留给下次启动
                com.catclaw.video.data.prefs.Prefs
                    .clearSubscriptionLoadGuard(appContext, importGuard)
            }
        }

    /** 本地订阅字节校验 + 落私有目录；裸订阅文件和 zip 里的 inner 配置共用。 */
    private fun saveLocalSubscription(bytes: ByteArray, displayName: String): Result<java.io.File> {
        if (bytes.size > LocalSubscriptionStore.MAX_BYTES) {
            return Result.failure(
                IllegalStateException(
                    "文件过大（超过 ${LocalSubscriptionStore.MAX_BYTES / 1024 / 1024} MB），不像是订阅配置文件"
                )
            )
        }
        val decoded = when (val r = SubscriptionDecoder.decodeLocalBytes(bytes)) {
            is SubscriptionDecoder.Result.Ok -> r.text
            is SubscriptionDecoder.Result.Fail -> return Result.failure(IllegalStateException(r.message))
        }
        // 只有能解析出站点或多仓线路的文件才算订阅配置，避免把普通文件存进「已保存的订阅」
        val parsed = TvBoxConfigParser.parse(decoded, displayName, "", 0, 0)
        if (parsed is TvBoxConfigParser.LoadResult.Fail) {
            return Result.failure(
                IllegalStateException("文件不是可用的 TVBox 订阅配置：${parsed.message}")
            )
        }
        return runCatching { LocalSubscriptionStore.save(appContext.filesDir, bytes) }
            .fold(
                onSuccess = { Result.success(it) },
                onFailure = { Result.failure(IllegalStateException("保存本地订阅失败：${it.message}")) },
            )
    }

    private fun saveLocalPythonScript(bytes: ByteArray, displayName: String): java.io.File {
        val dir = java.io.File(appContext.filesDir, "local-python").apply { mkdirs() }
        val hash = LocalSubscriptionStore.sha256Hex(bytes).take(16)
        val file = java.io.File(dir, "python-$hash.py")
        if (!file.isFile || file.length() != bytes.size.toLong()) {
            file.writeBytes(bytes)
        }
        return file
    }

    private fun looksLikePythonSource(bytes: ByteArray): Boolean {
        if (bytes.isEmpty()) return false
        val text = runCatching {
            String(bytes, 0, minOf(bytes.size, 64 * 1024), Charsets.UTF_8)
        }.getOrDefault("")
        return text.contains("@header(") ||
            (text.contains("class Spider") &&
                (text.contains("def homeContent") || text.contains("def playerContent")))
    }

    /** 文件选择器给的 uri 一般没有可读路径，显示名要从 OpenableColumns.DISPLAY_NAME 查。 */
    private fun queryFileDisplayName(uri: android.net.Uri): String? {
        val fromResolver = runCatching {
            appContext.contentResolver.query(
                uri,
                arrayOf(android.provider.OpenableColumns.DISPLAY_NAME),
                null, null, null,
            )?.use { c ->
                if (c.moveToFirst()) {
                    val idx = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME)
                    if (idx >= 0) c.getString(idx) else null
                } else {
                    null
                }
            }
        }.getOrNull()
        return fromResolver?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment?.substringAfterLast('/')
    }

    /** 探测是不是多仓（用于 UI 先让用户选线）。本地订阅直接读私有目录里的副本。 */
    suspend fun probeLines(url: String): List<TvBoxConfigParser.SubscriptionLine> =
        withContext(Dispatchers.IO) {
            val clean = SubscriptionRef.parse(url).url
            // 猫源（本地 zip / 在线 index.js.md5）不是多仓订阅，不能拿 SubscriptionDecoder 去下载。
            if (com.catclaw.video.data.provider.NodeCatRuntime.isCatSourceUrl(clean)) {
                return@withContext emptyList()
            }
            val result = if (SubscriptionDecoder.isLocalUrl(clean)) {
                SubscriptionDecoder.fetchLocal(clean)
            } else {
                SubscriptionDecoder.fetch(clean)
            }
            when (result) {
                is SubscriptionDecoder.Result.Ok -> TvBoxConfigParser.probeLines(result.text)
                else -> emptyList()
            }
        }

    /** 已保存/加载过的订阅（源配置页的订阅管理列表；本地 Python 脚本已单列）。 */
    suspend fun refreshSavedSubscriptions() {
        _savedSubscriptions.value = withContext(Dispatchers.IO) {
            val migrated = runCatching { migrateLegacyPythonSubscriptions() }.getOrDefault(false)
            if (migrated) {
                reloadPythonSources()
                reconcileSelectionAfterPythonChange()
            }
            runCatching { db.listSubscriptionRows() }.getOrDefault(emptyList())
        }
    }

    /** 启用/停用一条 Python 脚本源；可同时启用多个，启用后的站点立即并入站点列表。 */
    suspend fun setPythonSourceEnabled(id: String, enabled: Boolean) {
        withContext(Dispatchers.IO) {
            runCatching { PythonSourceStore.setEnabled(appContext.filesDir, id, enabled) }
            reloadPythonSources()
            reconcileSelectionAfterPythonChange()
        }
    }

    /** 从独立列表移除 Python 脚本源，并只清理应用私有目录里的脚本副本。 */
    suspend fun removePythonSource(id: String) {
        withContext(Dispatchers.IO) {
            val removed = _pythonSources.value.firstOrNull { it.id == id }
            runCatching { PythonSourceStore.remove(appContext.filesDir, id) }
            if (removed != null) {
                val ownedDir = runCatching {
                    java.io.File(appContext.filesDir, "local-python").canonicalFile
                }.getOrNull()
                val script = runCatching { java.io.File(removed.scriptPath).canonicalFile }.getOrNull()
                if (ownedDir != null && script != null && script.parentFile == ownedDir) {
                    runCatching { script.delete() }
                }
            }
            reloadPythonSources()
            reconcileSelectionAfterPythonChange()
        }
    }

    /** 给已保存的订阅改名（不改地址、不重置顺序，也不打断当前播放）。 */
    suspend fun renameSubscription(url: String, newName: String): Boolean {
        val clean = newName.trim().take(60)
        if (clean.isEmpty()) return false
        val changed = withContext(Dispatchers.IO) {
            runCatching { db.renameSubscription(url, clean) }.getOrDefault(0)
        }
        if (changed > 0) refreshSavedSubscriptions()
        return changed > 0
    }

    /** 从历史里移除一条订阅（不影响当前已加载的站点）。 */
    suspend fun forgetSubscription(url: String) {
        withContext(Dispatchers.IO) { runCatching { db.removeSubscription(url) } }
        refreshSavedSubscriptions()
        if (_activeSubscriptionUrl.value == url) _activeSubscriptionUrl.value = null
        // 本地导入的副本：没有任何已保存订阅再引用同一个文件时删掉，避免残留（原文件不受影响）
        if (LocalSubscriptionStore.isLocalUrl(url)) {
            val path = LocalSubscriptionStore.localPath(url)
            val stillReferenced = _savedSubscriptions.value.any {
                LocalSubscriptionStore.localPath(it.url) == path
            }
            if (!stillReferenced) {
                withContext(Dispatchers.IO) { LocalSubscriptionStore.deleteOwnedCopy(appContext.filesDir, url) }
            }
        }
        // 本地猫源 zip 解压出来的私有 bundle 同样在没人引用时清理
        if (LocalCatBundleStore.isUrl(url)) {
            val id = LocalCatBundleStore.idFromUrl(url)
            val stillReferenced = _savedSubscriptions.value.any {
                LocalCatBundleStore.idFromUrl(it.url) == id
            }
            if (!stillReferenced) {
                withContext(Dispatchers.IO) {
                    LocalCatBundleStore.delete(
                        java.io.File(appContext.filesDir, "node-runtime"),
                        url,
                    )
                }
            }
        }
    }

    // ── 站点与分类 ──────────────────────────────────────────────

    /**
     * 站点 / 分类是**容器级状态**，加载不能绑定某个页面的组合生命周期。
     *
     * <p>以前首页用 `rememberCoroutineScope().launch { selectSite(...) }`：
     * 用户在分类还在拉的时候点进详情、切底部 tab，首页组合销毁 → 协程取消 →
     * 取消异常被 [selectSite] 的 catch 吞掉，写成
     * 「拉取分类失败：rememberCoroutineScope left the composition」，
     * 回到首页就挂着这条假错误（真机上必现）。现在加载放在容器自己的作用域里跑完。</p>
     */
    private val siteScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var siteJob: Job? = null
    /** 换站请求代号：只有最新一次请求允许收尾 loading。 */
    private var siteEpoch = 0

    /** 换站 + 拉分类：立刻返回，不依赖调用方生命周期；连点只保留最后一次。 */
    fun selectSiteAsync(site: VodSite) {
        siteJob?.cancel()
        siteJob = siteScope.launch { selectSiteInternal(site, ++siteEpoch) }
    }

    /** 等当前换站+分类跑完；调用方被取消也不会中断这次加载（它在 [siteScope] 里）。 */
    suspend fun awaitSiteSelected() {
        siteJob?.join()
    }

    suspend fun selectSite(site: VodSite) = selectSiteInternal(site, siteEpoch)

    private suspend fun selectSiteInternal(site: VodSite, token: Int) {
        // 换站才清首页缓存；同站刷新（分类补拉/下拉刷新）要保留已加载的分页
        if (_currentSite.value?.key != site.key) {
            resetHomeState()
            // 先清空旧站分类，首页会等 loading 结束再取首屏，避免拿旧分类发一次请求
            _categories.value = emptyList()
        }
        _currentSite.value = site
        com.catclaw.video.data.prefs.Prefs.setSiteKey(appContext, site.key)
        _loading.value = true
        _error.value = null
        // 猫源站点的分类要从 Node 里取，崩溃常发生在这一步；打点便于事后定位
        BootTrace.mark("site.select.begin", "site=${site.name.take(40)} kind=${site.spiderKind}")
        try {
            val cats = repo.getCategories(site)
            _categories.value = cats
            BootTrace.mark("site.categories.ok", "site=${site.name.take(40)} count=${cats.size}")
            if (cats.isEmpty()) {
                val note = repo.availabilityNote(site)
                _error.value = note ?: "该站点没有返回分类（站点可能已失效）"
            }
        } catch (c: CancellationException) {
            // 被更新的换站请求取消（或应用退出）不是「拉取失败」，原样抛出让调用链感知取消
            throw c
        } catch (t: Throwable) {
            _error.value = "拉取分类失败：${t.message}"
            _categories.value = emptyList()
        } finally {
            // 只有最后一次请求才能收尾 loading；被取消的旧请求不能把新请求的 loading 关掉
            if (token == siteEpoch) _loading.value = false
        }
    }

    fun cachePlaySources(key: String, sources: List<com.catclaw.video.data.model.VodPlaySource>) {
        playSourceCache[key] = sources
    }

    fun cachedPlaySources(key: String): List<com.catclaw.video.data.model.VodPlaySource>? =
        playSourceCache[key]

    /** 缓存详情（线路 + 简介）；同时刷新线路缓存，两个入口读到的是同一份数据。 */
    fun cacheDetail(key: String, detail: com.catclaw.video.data.model.VodDetail) {
        detailCache[key] = detail
        playSourceCache[key] = detail.sources
    }

    fun cachedDetail(key: String): com.catclaw.video.data.model.VodDetail? = detailCache[key]

    // ── 观看记录（UI 用挂起函数包裹，避免在主线程直接查库） ──────────

    /** 按 TVBox `HISTORY_NUM` / `HISTORY_MERGE` 读取观看记录。 */
    private fun historyRows(limit: Int): List<VideoDatabase.HistoryRow> =
        db.listHistory(
            limit = limit,
            keepMax = com.catclaw.video.data.prefs.Prefs.historyLimit(appContext),
            mergeSameName = com.catclaw.video.data.prefs.Prefs.historyMerge(appContext),
        )

    suspend fun recentHistory(limit: Int = 8): List<VideoDatabase.HistoryRow> =
        withContext(Dispatchers.IO) {
            runCatching { historyRows(limit) }.getOrDefault(emptyList())
        }

    /** 「我的」页观看记录列表（受历史数量上限约束）。 */
    suspend fun watchHistory(limit: Int = 200): List<VideoDatabase.HistoryRow> =
        withContext(Dispatchers.IO) {
            runCatching { historyRows(limit) }.getOrDefault(emptyList())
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

    // ── 构造收尾 ───────────────────────────────────────────────────
    // 必须放在类体**最后**：Kotlin 按源码顺序执行属性初始化与 init 块，
    // 这段里会启动协程去调 loadSubscription → resetHomeState()，
    // 而 homeXxxState 这些 Compose 状态声明在上面。
    // 以前这个 init 放在中间，IO 协程抢在状态字段初始化前跑到，
    // resetHomeState() 写的是 null 的 MutableState → 启动时报
    // 「恢复上次订阅失败：Attempt to invoke ... MutableState.setValue on a null object reference」。
    init {
        // 本地代理必须最早起来：爬虫的 getAddress()/getPort() 和网盘配置页都依赖它，
        // 晚起会让首次请求拿到空端口（表现为「云盘配置页打不开」）。
        runCatching { proxy.start() }
            .onFailure { _error.value = "本地代理启动失败：${it.message}" }
        // 手机推送服务常驻（与 TVBox ControlManager 一致）：先听端口，
        // 用户点「手机推送」时二维码里的地址就是可用的，不用等启动。
        startPushServer()
        // 启动时恢复上次的订阅：原版是重启后由订阅重放恢复的，
        // 少了这一步，重装/重启后首页永远是「还没有片源」。
        restoreLastSubscription()
        // 订阅列表要能立刻显示，不必等恢复完成
        kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch {
            runCatching { refreshSavedSubscriptions() }
        }
    }

    companion object {
        @Volatile
        private var instance: AppContainer? = null

        /**
         * 进程内唯一的容器。
         *
         * <p>以前在 Composable 里 `remember { AppContainer(context) }`，Activity 每次重建
         * （电视上换分辨率、切前后台、系统回收 UI）都会新建一个容器：代理服务再起一份、
         * 旧的那份没人停 → 端口从 9978 顺延到 9979（真机日志实证），状态也要重拉一遍。
         * 容器里只有 applicationContext 与进程级服务，本来就该是单例。</p>
         */
        fun get(context: Context): AppContainer =
            instance ?: synchronized(this) {
                instance ?: AppContainer(context.applicationContext).also { instance = it }
            }
    }
}
