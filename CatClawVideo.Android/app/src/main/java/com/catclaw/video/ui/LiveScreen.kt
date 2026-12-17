package com.catclaw.video.ui

import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.items
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.live.EpgApi
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.LocalSnackbar
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.URI
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.TimeUnit

/** 一个直播频道。 */
data class LiveChannel(
    val name: String,
    val group: String,
    val logo: String?,
    val url: String,
    /** M3U 的 tvg-id / tvg-name，用于 EPG 匹配。 */
    val tvgId: String? = null,
    /** M3U 回看属性：catchup / catchup-source / catchup-days。 */
    val catchup: String? = null,
    val catchupSource: String? = null,
    val catchupDays: Int = 0,
) {
    /** 收藏用的稳定键（同一分组内频道名唯一即可）。 */
    val favoriteKey: String get() = "$group#$name"
}

private val liveHttp: OkHttpClient by lazy {
    OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(25, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()
}

/** 直播源返回非 2xx 时抛的异常，用来把「HTTP 404」和普通网络错误区分开。 */
private class LiveHttpException(val code: Int) : Exception("HTTP $code")

/**
 * 直播页（ON AIR 直播台）：用户自行添加 M3U/M3U8 直播源，解析成频道后按分组浏览。
 *
 * <p>改版后的信息结构：竖屏 = 沉浸直播舞台 + 双列频道卡；横屏 / 电视 = 左频道栏 +
 * 中舞台 + 右今日节目单。布局形态见 [liveLayoutMode]，窄横屏手机会回退到单列滚动。</p>
 *
 * <p>不内置任何频道，也不假装有直播源：第一次进入就是「添加直播源」的空态。
 * 解析失败的地址会直接报错，不会静默变成空列表。</p>
 */
@Composable
fun LiveScreen(
    container: AppContainer,
    bottomBar: (@Composable () -> Unit)?,
    landscape: Boolean,
    onPlayLive: (LiveChannel, List<LiveChannel>, Int) -> Unit,
) {
    val context = LocalContext.current
    val snackbar = LocalSnackbar.current
    val config = LocalConfiguration.current

    // ── 直播页会话：从播放页 / 其它 Tab 返回时恢复频道与浏览状态，不重新拉源 ──
    // 首次进入（或配置恢复后外部改了来源）从 Prefs 恢复「上次选中的直播源」；
    // 正常情况下直接复用 AppContainer 里保留的会话（频道、分组、搜索、选中频道、滚动）。
    val session = container.liveSession
    val storedUrls = remember { Prefs.liveUrls(context) }
    val storedActiveUrl = remember { Prefs.liveActiveUrl(context) }
    val storedMergeAll = remember { Prefs.liveMergeAll(context) }
    remember { session.syncFromStorage(storedUrls, storedActiveUrl, storedMergeAll) }

    var urls by remember { mutableStateOf(session.urls) }
    var currentUrl by remember { mutableStateOf(session.currentUrl) }
    /** 合并全部直播源：把多个源的频道并到一个列表里（对齐 TVBox 的多源直播）。 */
    var mergeAll by remember { mutableStateOf(session.mergeAll) }
    var channels by remember { mutableStateOf(session.channels) }
    /** 当前 channels 对应的请求键（见 liveRequestKey）；用于返回时判断缓存是否命中。 */
    var loadedKey by remember { mutableStateOf(session.loadedKey) }
    val initialRequestKey = liveRequestKey(session.urls, session.currentUrl, session.mergeAll)
    var loading by remember {
        mutableStateOf(initialRequestKey != null && (session.loadedKey != initialRequestKey || session.channels.isEmpty()))
    }
    var error by remember { mutableStateOf<String?>(null) }
    var selectedGroup by remember { mutableStateOf(session.selectedGroup) }
    var selectedChannel by remember { mutableStateOf(session.selectedChannel) }
    /** 直播源配置弹层（选择当前源 / 全部源合并 / 删除 / 新增）。 */
    var showSources by remember { mutableStateOf(false) }
    var input by remember { mutableStateOf("") }
    /** 添加直播源时的校验错误（和加载错误分开，避免旧版「地址写错却显示加载失败」）。 */
    var sourceError by remember { mutableStateOf<String?>(null) }
    var reloadTick by remember { mutableIntStateOf(0) }
    var query by remember { mutableStateOf(session.query) }
    var favoritesOnly by remember { mutableStateOf(session.favoritesOnly) }
    var favorites by remember { mutableStateOf(Prefs.liveFavorites(context)) }
    // EPG 模板优先级：用户覆盖 > 订阅声明 > 内置默认
    val epgTemplate = Prefs.epgUrl(context).ifBlank {
        container.epgTemplate ?: EpgApi.DEFAULT_TEMPLATE
    }
    val epgBaseKey = selectedChannel?.let { "${it.group}#${it.name}#${it.url}" }
    /** 节目单查看的日期偏移（0 = 今天，-1 = 昨天，1 = 明天），对齐 TVBox 的 7 天节目单。 */
    var epgDayOffset by remember { mutableIntStateOf(0) }
    val currentEpgKey = "${epgBaseKey.orEmpty()}|$epgTemplate|$epgDayOffset"
    // 会话里有同一频道 / 同一日期 / 同一模板的节目单时直接恢复，避免返回时先闪「暂无节目单」再加载。
    var epgItems by remember {
        mutableStateOf(
            if (epgBaseKey != null && session.epgKey == currentEpgKey && session.epgItems.isNotEmpty()) {
                session.epgItems
            } else {
                emptyList()
            },
        )
    }
    var epgLoading by remember { mutableStateOf(false) }
    var showEpg by remember { mutableStateOf(false) }
    var epgReloadTick by remember { mutableIntStateOf(0) }
    /** 关掉弹层后让电视端把焦点还给频道栏（0 起，仅在电视布局被消费）。 */
    var focusTick by remember { mutableIntStateOf(0) }

    // ── 舞台静音预览：当前选中频道自动起一个静音 ExoPlayer；首帧出来前舞台仍是 ident ──
    // 切换选中频道会换预览；离开列表页（切 Tab / 退出）在 onDispose 里释放；进入播放页则交接给播放页。
    val livePreview = container.livePreview
    val previewUrl = selectedChannel?.url?.takeIf { it.isNotBlank() }
    LaunchedEffect(previewUrl) {
        if (previewUrl == null) livePreview.release() else livePreview.start(context, previewUrl)
    }
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { livePreview.onHostStop() }
    LifecycleEventEffect(Lifecycle.Event.ON_START) { livePreview.onHostStart() }
    val stagePreview = livePreview.player
        ?.takeIf { previewUrl != null && livePreview.url == previewUrl }
        ?.let { LiveStagePreview(player = it, ready = livePreview.ready) }

    /**
     * 布局形态：纯按「方向 + 实际可用宽高」决定（不看设备是手机还是电视）。
     * 宽 ≥ 780dp 的横屏（20:9 手机横屏 / 平板 / 电视）走三栏；
     * 更窄的横屏（16:9 老手机、极窄盒子）回退单列滚动，避免三栏被压成一条缝。
     */
    val tvMode = liveLayoutMode(
        widthDp = config.screenWidthDp.toFloat(),
        heightDp = config.screenHeightDp.toFloat(),
        landscape = landscape,
    ) == LiveLayoutMode.TV

    /**
     * 把当前页面快照收进直播会话。离开直播页（进直播播放页 / 切 Tab）时调用，
     * 返回后直接恢复已加载的频道与浏览位置，不重新请求 M3U、不把源重置回第一个。
     */
    fun snapshotSession() {
        session.savePage(
            urls = urls,
            currentUrl = currentUrl,
            mergeAll = mergeAll,
            loadedKey = loadedKey,
            channels = channels,
            selectedGroup = selectedGroup,
            selectedChannel = selectedChannel,
            query = query,
            favoritesOnly = favoritesOnly,
        )
    }

    fun playChannel(channel: LiveChannel) {
        snapshotSession()
        // 频道记忆：下次进直播页优先选中最后播放的频道（TVBox LIVE_CHANNEL）
        Prefs.setLiveLastChannel(context, channel.name)
        // 舞台已经在静音预览这个频道时，把同一个 ExoPlayer 交给播放页：不重建、不重新 prepare。
        container.livePreview.prepareHandoff(channel.url)
        // 播放页要拿完整频道列表：跨分组换台和播放页频道列表都依赖全部频道，
        // 只传当前分组会让「跨分组」永远无组可跨（TVBox 也是整组列表进播放页）。
        onPlayLive(channel, channels, channels.indexOf(channel).coerceAtLeast(0))
    }

    /** 回看：把 EPG 节目时间代进 M3U 的 catchup-source 模板。 */
    fun replay(channel: LiveChannel, item: EpgItem) {
        val replayUrl = buildReplayUrl(channel, item) ?: return
        val fake = channel.copy(
            name = "${channel.name} · 回看",
            url = replayUrl,
            catchup = null,
            catchupSource = null,
            catchupDays = 0,
        )
        showEpg = false
        epgDayOffset = 0
        focusTick++
        snapshotSession()
        onPlayLive(fake, listOf(fake), 0)
    }

    suspend fun load(url: String, key: String) {
        loading = true
        error = null
        loadedKey = null
        channels = emptyList()
        selectedChannel = null
        selectedGroup = null
        try {
            val text = withContext(Dispatchers.IO) {
                val request = Request.Builder()
                    .url(url)
                    .header("User-Agent", "okhttp/4.12.0")
                    .build()
                liveHttp.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) throw LiveHttpException(response.code)
                    response.body?.string().orEmpty()
                }
            }
            if (text.isBlank()) {
                error = "直播源内容为空"
            } else {
                val parsed = parseM3u(text)
                if (parsed.isEmpty()) {
                    error = "没有解析出频道，请确认是 M3U / M3U8 直播源"
                } else {
                    channels = parsed
                    loadedKey = key
                    // 频道记忆：优先恢复上次播放的频道；分组默认落在它所在的组
                    val remembered = Prefs.liveLastChannel(context)
                    val pick = parsed.firstOrNull { it.name == remembered } ?: parsed.first()
                    selectedGroup = pick.group
                    selectedChannel = pick
                }
            }
        } catch (ce: CancellationException) {
            throw ce
        } catch (t: Throwable) {
            error = if (t is LiveHttpException) "直播源返回 HTTP ${t.code}"
            else "加载失败：${t.message ?: t.javaClass.simpleName}"
        } finally {
            loading = false
        }
    }

    suspend fun loadAll(key: String) {
        loading = true
        error = null
        loadedKey = null
        channels = emptyList()
        selectedChannel = null
        selectedGroup = null
        try {
            val merged = mutableListOf<LiveChannel>()
            var failed = 0
            for (url in urls) {
                val text = withContext(Dispatchers.IO) {
                    try {
                        val request = Request.Builder()
                            .url(url)
                            .header("User-Agent", "okhttp/4.12.0")
                            .build()
                        liveHttp.newCall(request).execute().use { response ->
                            if (response.isSuccessful) response.body?.string().orEmpty() else ""
                        }
                    } catch (ce: CancellationException) {
                        throw ce
                    } catch (_: Throwable) {
                        ""
                    }
                }
                if (text.isBlank()) {
                    failed++
                } else {
                    merged += parseM3u(text)
                }
            }
            val distinct = merged.distinctBy { "${it.group}#${it.name}#${it.url}" }
            if (distinct.isEmpty()) {
                error = if (failed == urls.size) {
                    "所有直播源都加载失败"
                } else {
                    "所有直播源都没有解析出频道"
                }
            } else {
                channels = distinct
                loadedKey = key
                val remembered = Prefs.liveLastChannel(context)
                val pick = distinct.firstOrNull { it.name == remembered } ?: distinct.first()
                selectedGroup = pick.group
                selectedChannel = pick
            }
        } finally {
            loading = false
        }
    }

    val requestKey = liveRequestKey(urls, currentUrl, mergeAll)
    LaunchedEffect(requestKey, urls, reloadTick) {
        if (requestKey == null) {
            // 没有任何直播源：清空加载态，empty 分支会显示添加引导
            loading = false
            error = null
            loadedKey = null
            channels = emptyList()
            selectedChannel = null
            selectedGroup = null
            return@LaunchedEffect
        }
        // 同一请求已有缓存（从直播播放页 / 其它 Tab 返回）：直接复用，不刷新页面。
        if (requestKey == loadedKey && channels.isNotEmpty()) {
            loading = false
            error = null
            return@LaunchedEffect
        }
        if (mergeAll) loadAll(requestKey) else load(requestKey, requestKey)
    }

    // 远程推送直播源（手机控制页 /action?do=liveApi）：写入本地并立即切到该源
    LaunchedEffect(Unit) {
        container.pendingLiveApi.collect { req ->
            if (req != null) {
                Prefs.addLiveUrl(context, req.url)
                urls = Prefs.liveUrls(context)
                mergeAll = false
                currentUrl = req.url
                Prefs.setLiveActiveUrl(context, req.url)
                Prefs.setLiveMergeAll(context, false)
                container.consumeLiveApi(req.id)
            }
        }
    }

    // 节目单：只给当前选中的频道按需拉，避免一次请求几百个频道；成功结果写入会话供返回恢复。
    LaunchedEffect(currentEpgKey, epgReloadTick) {
        if (epgReloadTick == 0 && epgBaseKey != null && session.epgKey == currentEpgKey && epgItems.isNotEmpty()) {
            epgLoading = false
            return@LaunchedEffect
        }
        val channel = selectedChannel
        if (channel == null) {
            epgItems = emptyList()
            epgLoading = false
            return@LaunchedEffect
        }
        // 进入新的加载（换频道 / 换天 / 手动重载）：先让旧缓存失效，成功后再写回。
        session.epgKey = null
        session.epgItems = emptyList()
        epgLoading = true
        epgItems = emptyList()
        try {
            epgItems = EpgApi.load(epgTemplate, epgQueryName(channel.name), epgDayMs(epgDayOffset))
            if (epgItems.isNotEmpty()) {
                session.epgKey = currentEpgKey
                session.epgItems = epgItems
            }
        } finally {
            epgLoading = false
        }
    }

    fun openSources() {
        sourceError = null
        showSources = true
    }

    fun closeSources() {
        showSources = false
        sourceError = null
        focusTick++
    }

    fun submitSource() {
        val raw = input.trim()
        when {
            raw.isEmpty() -> {
                sourceError = "请先粘贴直播源地址"
                return
            }
            !raw.startsWith("http://") && !raw.startsWith("https://") -> {
                sourceError = "请输入 http(s) 开头的直播源地址"
                return
            }
        }
        Prefs.addLiveUrl(context, raw)
        urls = Prefs.liveUrls(context)
        mergeAll = false
        currentUrl = raw
        Prefs.setLiveActiveUrl(context, raw)
        Prefs.setLiveMergeAll(context, false)
        input = ""
        sourceError = null
        showSources = false
        focusTick++
        snackbar.show("已添加直播源：${hostOf(raw)}")
    }

    fun removeSource(url: String) {
        Prefs.removeLiveUrl(context, url)
        val remaining = Prefs.liveUrls(context)
        urls = remaining
        if (remaining.isEmpty()) {
            mergeAll = false
            currentUrl = null
            channels = emptyList()
            loadedKey = null
            loading = false
            selectedChannel = null
            selectedGroup = null
            error = null
            showSources = false
            showEpg = false
            epgDayOffset = 0
            epgItems = emptyList()
            epgLoading = false
            focusTick++
            Prefs.setLiveActiveUrl(context, null)
            Prefs.setLiveMergeAll(context, false)
            snackbar.show("已移除全部直播源")
            return
        }
        val nextMerge = mergeAll && remaining.size > 1
        val nextCurrent = currentUrl?.takeIf { it != url && it in remaining } ?: remaining.first()
        mergeAll = nextMerge
        currentUrl = nextCurrent
        Prefs.setLiveActiveUrl(context, nextCurrent)
        Prefs.setLiveMergeAll(context, nextMerge)
        snackbar.show("已移除直播源：${hostOf(url)}")
    }

    fun pickSource(url: String) {
        mergeAll = false
        currentUrl = url
        Prefs.setLiveActiveUrl(context, url)
        Prefs.setLiveMergeAll(context, false)
        closeSources()
        snackbar.show("已切换直播源：${hostOf(url)}")
    }

    fun pickMerge() {
        if (urls.size <= 1) return
        mergeAll = true
        val active = currentUrl?.takeIf { it in urls } ?: urls.firstOrNull()
        currentUrl = active
        Prefs.setLiveActiveUrl(context, active)
        Prefs.setLiveMergeAll(context, true)
        closeSources()
        snackbar.show("已合并 ${urls.size} 个直播源")
    }

    fun openEpg() {
        epgDayOffset = 0
        showEpg = true
    }

    fun closeEpg() {
        showEpg = false
        epgDayOffset = 0
        focusTick++
    }

    fun toggleFavorite(channel: LiveChannel) {
        val nowFavorite = Prefs.toggleLiveFavorite(context, channel.favoriteKey)
        favorites = Prefs.liveFavorites(context)
        snackbar.show(if (nowFavorite) "已收藏：${channel.name}" else "已取消收藏：${channel.name}")
    }

    fun clearFilters() {
        query = ""
        favoritesOnly = false
        selectedGroup = null
    }

    val groups = remember(channels) { channels.map { it.group }.distinct() }
    val visibleChannels = remember(channels, selectedGroup, query, favoritesOnly, favorites) {
        val keyword = query.trim()
        channels.filter { channel ->
            val inGroup = selectedGroup == null || channel.group == selectedGroup
            val inFavorites = !favoritesOnly || channel.favoriteKey in favorites
            val hit = keyword.isEmpty() ||
                channel.name.contains(keyword, ignoreCase = true) ||
                channel.group.contains(keyword, ignoreCase = true)
            inGroup && inFavorites && hit
        }
    }
    val selectedNumber = channels.indexOf(selectedChannel).let { if (it >= 0) it + 1 else 0 }
    val gridScrollKey = requestKey?.let { "grid:$it" }
    val savedGridScroll = session.scrollFor(gridScrollKey)

    val model = LiveUiModel(
        urls = urls,
        currentUrl = currentUrl,
        mergeAll = mergeAll,
        channels = channels,
        visibleChannels = visibleChannels,
        groups = groups,
        selectedGroup = selectedGroup,
        selectedChannel = selectedChannel,
        selectedNumber = selectedNumber,
        favorites = favorites.toSet(),
        favoritesOnly = favoritesOnly,
        favoriteCount = favorites.size,
        query = query,
        epg = epgItems,
        epgLoading = epgLoading,
        canReplay = !selectedChannel?.catchupSource.isNullOrBlank(),
        focusTick = focusTick,
        initialGridIndex = savedGridScroll.index,
        initialGridOffset = savedGridScroll.offset,
    )
    val actions = LiveUiActions(
        selectGroup = { selectedGroup = it },
        setQuery = { query = it },
        toggleFavoritesOnly = {
            favoritesOnly = !favoritesOnly
            if (favoritesOnly && favorites.isEmpty()) {
                snackbar.show("还没有收藏频道，点频道上的星标收藏")
            }
        },
        selectChannel = { selectedChannel = it },
        play = { playChannel(it) },
        toggleFavorite = { channel -> toggleFavorite(channel) },
        openEpg = { openEpg() },
        openSources = { openSources() },
        pickSource = { pickSource(it) },
        pickMerge = { pickMerge() },
        replay = { channel, item -> replay(channel, item) },
        reloadEpg = { epgReloadTick++ },
        clearFilters = { clearFilters() },
        saveGridPosition = { index, offset -> session.saveScroll(gridScrollKey, index, offset) },
    )

    val headerMeta = when {
        urls.isEmpty() -> "还没有直播源"
        loading -> "正在解析频道…"
        channels.isEmpty() -> "暂无频道"
        else -> "${channels.size} 个频道 · ${groups.size} 个分组"
    }
    val headerSourceSummary = if (urls.isEmpty()) null else liveSourceLabel(urls, currentUrl, mergeAll)

    // 离开直播页（进播放页 / 切 Tab / 退出）时保存会话；返回时直接恢复，不刷新已加载的频道。
    DisposableEffect(Unit) {
        onDispose {
            snapshotSession()
            // 进播放页：若已 prepareHandoff，预览播放器保留给 LivePlayerScreen；否则释放。
            container.livePreview.onListDisposed()
        }
    }

    CatClawScreen(
        topBar = if (tvMode) null else {
            {
                LivePhoneHeader(
                    meta = headerMeta,
                    onOpenSources = { openSources() },
                    sourceSummary = headerSourceSummary,
                    sourceCount = urls.size,
                )
            }
        },
        bottomBar = bottomBar,
    ) {
        LiveAdaptiveContent(
            model = model,
            actions = actions,
            tv = tvMode,
            landscape = landscape,
            empty = urls.isEmpty(),
            loading = loading,
            error = error,
            input = input,
            sourceError = sourceError,
            onInputChange = { input = it; sourceError = null },
            onSubmitInput = { submitSource() },
            onRetry = { reloadTick++ },
            stagePreview = stagePreview,
        )
    }

    if (showSources) {
        LiveSourceDialog(
            urls = urls,
            currentUrl = currentUrl,
            mergeAll = mergeAll,
            input = input,
            error = sourceError,
            onInputChange = { input = it; sourceError = null },
            onPickSource = { pickSource(it) },
            onPickMerge = { pickMerge() },
            onRemoveSource = { removeSource(it) },
            onSubmit = { submitSource() },
            onDismiss = { closeSources() },
        )
    }

    if (showEpg) {
        val channel = selectedChannel
        LiveEpgDialog(
            channel = channel,
            channelNumber = selectedNumber,
            items = epgItems,
            loading = epgLoading,
            dayOffset = epgDayOffset,
            canReplay = !channel?.catchupSource.isNullOrBlank(),
            onDayChange = { epgDayOffset = it },
            onReplay = { item -> channel?.let { replay(it, item) } },
            onPlayLive = {
                if (channel != null) {
                    closeEpg()
                    playChannel(channel)
                }
            },
            onReload = { epgReloadTick++ },
            onDismiss = { closeEpg() },
        )
    }
}

/** 把节目起止时间代进 catchup-source；模板无占位符时按 `?start=&end=` 追加。 */
internal fun buildReplayUrl(channel: LiveChannel, item: EpgItem): String? {
    val template = channel.catchupSource?.takeIf { it.isNotBlank() } ?: return null
    val start = item.startMs / 1000
    val end = item.endMs / 1000
    var url = template
        .replace("\${start}", start.toString())
        .replace("\${end}", end.toString())
        .replace("{start}", start.toString())
        .replace("{end}", end.toString())
    if (url == template) {
        val separator = if (url.contains('?')) "&" else "?"
        url = "$url${separator}start=$start&end=$end"
    }
    return url
}


/** 节目单可查看的日期：前 3 天到后 3 天。 */
internal val EpgDayOffsets = (-3..3).toList()

/** 日期偏移 -> 该日的时间戳（保持当前时刻，由 EpgApi 按 GMT+8 取日期）。 */
internal fun epgDayMs(offset: Int, nowMs: Long = System.currentTimeMillis()): Long =
    nowMs + offset * 24L * 60 * 60 * 1000

/**
 * EPG 查询用的频道名，对齐 TVBox 的 `getFirstPartBeforeSpace` + `normalizeEpgChannelName`：
 * 取第一个空格前的部分、去掉清晰度括号，CCTV 台统一成 CCTV1 / CCTV5+ 这类紧凑写法。
 */
internal fun epgQueryName(name: String): String {
    val trimmed = name.trim()
    var base = trimmed.substringBefore(' ').substringBefore('(').substringBefore('（').trim()
    if (base.isBlank()) base = trimmed
    val compact = base.replace("-", "").replace(" ", "")
    val cctv = Regex("(?i)^(CCTV\\d+(?:\\+|K)?)(?:[\\u4e00-\\u9fa5].*|$)").find(compact)
    if (cctv != null) return cctv.groupValues[1].uppercase(Locale.ROOT)
    if (compact.uppercase(Locale.ROOT).startsWith("CCTV")) return compact.uppercase(Locale.ROOT)
    return base
}

/** 日期条文案：今天 / 昨天 / 明天 / MM-dd。 */
internal fun epgDayLabel(offset: Int, nowMs: Long = System.currentTimeMillis()): String {
    if (offset == 0) return "今天"
    if (offset == -1) return "昨天"
    if (offset == 1) return "明天"
    val cal = java.util.Calendar.getInstance()
    cal.timeInMillis = nowMs
    cal.add(java.util.Calendar.DAY_OF_YEAR, offset)
    return SimpleDateFormat("MM-dd", Locale.US).format(cal.time)
}

internal fun formatEpgTime(ms: Long): String =
    SimpleDateFormat("HH:mm", Locale.US).format(Date(ms))

internal fun hostOf(url: String): String =
    runCatching { URI(url).host ?: url }.getOrDefault(url)

/**
 * 解析直播源：同时支持 M3U / M3U8 与 TVBox 直播 txt。
 *
 * <p>M3U：`#EXTINF:-1 group-title="央视" tvg-logo="…",CCTV-1` + 下一行地址；
 * TVBox txt：`央视,#genre#` 切分组，`频道名,地址`（可用 `#` 连多个备用地址）。
 * 没有 EXTINF 的纯 URL 列表也兼容，按「频道 1、频道 2」命名。</p>
 */
private fun parseM3u(text: String): List<LiveChannel> {
    val result = mutableListOf<LiveChannel>()
    var pendingName: String? = null
    var pendingGroup: String? = null
    var pendingLogo: String? = null
    var pendingTvgId: String? = null
    var pendingCatchup: String? = null
    var pendingCatchupSource: String? = null
    var pendingCatchupDays = 0
    var currentGroup: String? = null
    var plainIndex = 0

    fun emit(
        name: String?,
        group: String?,
        logo: String?,
        tvgId: String?,
        url: String,
        catchup: String?,
        catchupSource: String?,
        catchupDays: Int,
    ) {
        if (!looksLikeAddress(url)) return
        plainIndex++
        result += LiveChannel(
            name = name?.takeIf { it.isNotBlank() } ?: "频道 $plainIndex",
            group = group?.takeIf { it.isNotBlank() } ?: "未分组",
            logo = logo?.takeIf { it.isNotBlank() },
            url = url,
            tvgId = tvgId?.takeIf { it.isNotBlank() },
            catchup = catchup?.takeIf { it.isNotBlank() },
            catchupSource = catchupSource?.takeIf { it.isNotBlank() },
            catchupDays = catchupDays,
        )
    }

    text.lineSequence().forEach { rawLine ->
        val line = rawLine.trim()
        when {
            line.isEmpty() -> Unit
            line.startsWith("#EXTINF", ignoreCase = true) -> {
                val attrs = line.substringBefore(',')
                pendingGroup = attrValue(attrs, "group-title") ?: pendingGroup
                pendingLogo = attrValue(attrs, "tvg-logo")
                pendingTvgId = attrValue(attrs, "tvg-id")
                    ?: attrValue(attrs, "tvg-name")
                pendingCatchup = attrValue(attrs, "catchup")
                pendingCatchupSource = attrValue(attrs, "catchup-source")
                pendingCatchupDays = attrValue(attrs, "catchup-days")?.toIntOrNull() ?: 0
                val name = line.substringAfterLast(',').trim()
                pendingName = name.ifEmpty { attrValue(attrs, "tvg-name") }
            }
            line.startsWith("#EXTGRP:", ignoreCase = true) -> {
                currentGroup = line.substringAfter(':').trim().ifEmpty { null }
            }
            line.startsWith("#") -> Unit
            line.contains(',') -> {
                val name = line.substringBefore(',').trim()
                val address = line.substringAfter(',').trim()
                if (address.equals("#genre#", ignoreCase = true)) {
                    currentGroup = name.ifEmpty { null }
                } else if (looksLikeAddress(address)) {
                    address.split('#').forEach { candidate ->
                        emit(
                            name, pendingGroup ?: currentGroup, pendingLogo, pendingTvgId,
                            candidate.trim(), pendingCatchup, pendingCatchupSource,
                            pendingCatchupDays,
                        )
                    }
                    pendingName = null
                    pendingLogo = null
                    pendingTvgId = null
                    pendingCatchup = null
                    pendingCatchupSource = null
                    pendingCatchupDays = 0
                }
            }
            else -> {
                if (looksLikeAddress(line)) {
                    emit(
                        pendingName, pendingGroup ?: currentGroup, pendingLogo, pendingTvgId,
                        line, pendingCatchup, pendingCatchupSource, pendingCatchupDays,
                    )
                    pendingName = null
                    pendingLogo = null
                    pendingTvgId = null
                    pendingCatchup = null
                    pendingCatchupSource = null
                    pendingCatchupDays = 0
                }
            }
        }
    }
    // 去重必须带上频道名：不同频道可能共用同一个测试/备用地址
    return result.distinctBy { "${it.group}#${it.name}#${it.url}" }
}

private fun looksLikeAddress(value: String): Boolean =
    value.startsWith("http://", ignoreCase = true) ||
        value.startsWith("https://", ignoreCase = true) ||
        value.startsWith("rtmp", ignoreCase = true)

private fun attrValue(attrs: String, key: String): String? {
    val regex = Regex("""$key\s*=\s*"([^"]*)"""", RegexOption.IGNORE_CASE)
    return regex.find(attrs)?.groupValues?.getOrNull(1)
}
