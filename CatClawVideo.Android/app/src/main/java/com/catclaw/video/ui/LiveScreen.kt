package com.catclaw.video.ui

import android.content.pm.ActivityInfo
import android.view.KeyEvent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.ChevronLeft
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.catclaw.video.TvKeyRouter
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.live.EpgApi
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.ListSkeleton
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.RoundIconButton
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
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

/**
 * 直播页：用户自行添加 M3U/M3U8 直播源，解析成频道后按分组浏览。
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
    val scope = rememberCoroutineScope()

    var urls by remember { mutableStateOf(Prefs.liveUrls(context)) }
    var currentUrl by remember { mutableStateOf(urls.firstOrNull()) }
    /** 合并全部直播源：把多个源的频道并到一个列表里（对齐 TVBox 的多源直播）。 */
    var mergeAll by remember { mutableStateOf(false) }
    var channels by remember { mutableStateOf<List<LiveChannel>>(emptyList()) }
    var loading by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var selectedGroup by remember { mutableStateOf<String?>(null) }
    var selectedChannel by remember { mutableStateOf<LiveChannel?>(null) }
    var showAdd by remember { mutableStateOf(false) }
    var input by remember { mutableStateOf("") }
    var reloadTick by remember { mutableStateOf(0) }
    var query by remember { mutableStateOf("") }
    var favoritesOnly by remember { mutableStateOf(false) }
    var favorites by remember { mutableStateOf(Prefs.liveFavorites(context)) }
    var epgItems by remember { mutableStateOf<List<EpgItem>>(emptyList()) }
    var epgLoading by remember { mutableStateOf(false) }
    var showEpg by remember { mutableStateOf(false) }
    /** 节目单查看的日期偏移（0 = 今天，-1 = 昨天，1 = 明天），对齐 TVBox 的 7 天节目单。 */
    var epgDayOffset by remember { mutableIntStateOf(0) }

    // EPG 模板优先级：用户覆盖 > 订阅声明 > 内置默认
    val epgTemplate = Prefs.epgUrl(context).ifBlank {
        container.epgTemplate ?: EpgApi.DEFAULT_TEMPLATE
    }

    fun playChannel(channel: LiveChannel) {
        // 频道记忆：下次进直播页优先选中最后播放的频道（TVBox LIVE_CHANNEL）
        Prefs.setLiveLastChannel(context, channel.name)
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
        onPlayLive(fake, listOf(fake), 0)
    }

    suspend fun load(url: String) {
        loading = true
        error = null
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
                    if (!response.isSuccessful) {
                        error = "直播源返回 HTTP ${response.code}"
                        return@use ""
                    }
                    response.body?.string().orEmpty()
                }
            }
            if (text.isBlank()) {
                if (error == null) error = "直播源内容为空"
            } else {
                val parsed = parseM3u(text)
                if (parsed.isEmpty()) {
                    error = "没有解析出频道，请确认是 M3U / M3U8 直播源"
                } else {
                    channels = parsed
                    // 频道记忆：优先恢复上次播放的频道
                    val remembered = Prefs.liveLastChannel(context)
                    val pick = parsed.firstOrNull { it.name == remembered } ?: parsed.first()
                    selectedGroup = pick.group
                    selectedChannel = pick
                }
            }
        } catch (t: Throwable) {
            error = "加载失败：${t.message ?: t.javaClass.simpleName}"
        } finally {
            loading = false
        }
    }

    suspend fun loadAll() {
        loading = true
        error = null
        channels = emptyList()
        selectedChannel = null
        selectedGroup = null
        try {
            val merged = mutableListOf<LiveChannel>()
            var failed = 0
            for (url in urls) {
                val text = withContext(Dispatchers.IO) {
                    runCatching {
                        val request = Request.Builder()
                            .url(url)
                            .header("User-Agent", "okhttp/4.12.0")
                            .build()
                        liveHttp.newCall(request).execute().use { response ->
                            if (response.isSuccessful) response.body?.string().orEmpty() else ""
                        }
                    }.getOrDefault("")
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
                val remembered = Prefs.liveLastChannel(context)
                val pick = distinct.firstOrNull { it.name == remembered } ?: distinct.first()
                selectedGroup = pick.group
                selectedChannel = pick
            }
        } finally {
            loading = false
        }
    }

    LaunchedEffect(currentUrl, reloadTick, mergeAll, urls) {
        if (mergeAll) {
            loadAll()
        } else {
            currentUrl?.let { load(it) }
        }
    }

    // 远程推送直播源（手机控制页 /action?do=liveApi）：写入本地并立即切到该源
    LaunchedEffect(Unit) {
        container.pendingLiveApi.collect { req ->
            if (req != null) {
                Prefs.addLiveUrl(context, req.url)
                urls = Prefs.liveUrls(context)
                mergeAll = false
                currentUrl = req.url
                container.consumeLiveApi(req.id)
            }
        }
    }

    fun addSource(raw: String) {
        if (!raw.startsWith("http://") && !raw.startsWith("https://")) {
            error = "请输入 http(s) 开头的直播源地址"
            return
        }
        Prefs.addLiveUrl(context, raw)
        urls = Prefs.liveUrls(context)
        currentUrl = raw
        showAdd = false
        input = ""
    }

    fun removeCurrent() {
        if (mergeAll) return
        val url = currentUrl ?: return
        Prefs.removeLiveUrl(context, url)
        urls = Prefs.liveUrls(context)
        currentUrl = urls.firstOrNull()
        channels = emptyList()
        error = null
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

    // 节目单：只给当前选中的频道按需拉，避免一次请求几百个频道
    LaunchedEffect(selectedChannel?.name, epgTemplate, epgDayOffset) {
        val channel = selectedChannel ?: run {
            epgItems = emptyList()
            return@LaunchedEffect
        }
        epgLoading = true
        epgItems = EpgApi.load(epgTemplate, epgQueryName(channel.name), epgDayMs(epgDayOffset))
        epgLoading = false
    }

    CatClawScreen(
        topBar = {
            if (!landscape) {
                CatClawTopBar(
                    title = "直播",
                    subtitle = if (channels.isEmpty()) "LIVE CHANNELS" else "${channels.size} 个频道 · ${groups.size} 个分组",
                    actions = {
                        IconButton(onClick = { showAdd = true }) {
                            Icon(Icons.Default.Add, contentDescription = "添加直播源", tint = CatClaw.colors.textSecondary)
                        }
                    },
                )
            }
        },
        bottomBar = bottomBar,
    ) {
        if (landscape && urls.isNotEmpty()) {
            // 横屏：左栏频道列表，右栏大预览
            Row(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(start = Space.screenH, end = Space.screenH, top = Space.xs),
                horizontalArrangement = Arrangement.spacedBy(Space.lg),
            ) {
                LazyColumn(
                    modifier = Modifier.width(360.dp).fillMaxHeight(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    verticalArrangement = Arrangement.spacedBy(Space.md),
                ) {
                    item(key = "source") {
                        LiveSourceBar(
                            urls = urls,
                            current = currentUrl,
                            mergeAll = mergeAll,
                            onToggleMerge = { mergeAll = !mergeAll },
                            onPick = {
                                mergeAll = false
                                currentUrl = it
                            },
                            onAdd = { showAdd = true },
                            onRemove = { removeCurrent() },
                        )
                    }
                    when {
                        loading -> item(key = "loading") {
                            ListSkeleton(rows = 6, thumbWidth = 40.dp)
                        }
                        error != null -> item(key = "error") {
                            ErrorState(
                                title = "直播源加载失败",
                                message = error.orEmpty(),
                                onRetry = { reloadTick++ },
                            )
                        }
                        channels.isEmpty() -> item(key = "none") {
                            EmptyState(
                                icon = Icons.Default.LiveTv,
                                title = "这个直播源没有频道",
                                description = "换一个地址，或检查订阅里的直播源是否失效",
                                actionText = "添加直播源",
                                onAction = { showAdd = true },
                            )
                        }
                        else -> {
                            item(key = "filter") {
                                LiveFilterBar(
                                    query = query,
                                    onQueryChange = { query = it },
                                    favoritesOnly = favoritesOnly,
                                    favoriteCount = favorites.size,
                                    onToggleFavorites = { favoritesOnly = !favoritesOnly },
                                )
                            }
                            if (groups.size > 1) {
                                item(key = "groups") {
                                    LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                                        item(key = "all") {
                                            CatClawChip(
                                                text = "全部",
                                                trailingText = "${channels.size}",
                                                selected = selectedGroup == null,
                                                onClick = { selectedGroup = null },
                                            )
                                        }
                                        items(groups, key = { it }) { group ->
                                            CatClawChip(
                                                text = group,
                                                trailingText = "${channels.count { it.group == group }}",
                                                selected = selectedGroup == group,
                                                onClick = { selectedGroup = group },
                                            )
                                        }
                                    }
                                }
                            }
                            itemsIndexed(
                                visibleChannels,
                                key = { _, c -> "${c.group}#${c.name}#${c.url}" },
                            ) { _, channel ->
                                ChannelRow(
                                    channel = channel,
                                    number = channels.indexOf(channel) + 1,
                                    favorite = channel.favoriteKey in favorites,
                                    selected = channel.url == selectedChannel?.url,
                                    onClick = { selectedChannel = channel },
                                    onPlay = { playChannel(channel) },
                                    onToggleFavorite = {
                                        Prefs.toggleLiveFavorite(context, channel.favoriteKey)
                                        favorites = Prefs.liveFavorites(context)
                                    },
                                )
                            }
                        }
                    }
                }
                Box(modifier = Modifier.weight(1f).fillMaxHeight()) {
                    val channel = selectedChannel
                    when {
                        channel != null -> LivePreview(
                            channel = channel,
                            epg = epgItems,
                            epgLoading = epgLoading,
                            onPlay = { playChannel(channel) },
                            onOpenEpg = {
                                epgDayOffset = 0
                                showEpg = true
                            },
                            modifier = Modifier.fillMaxSize(),
                            tall = true,
                        )
                        loading -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            Text(
                                text = "正在解析频道…",
                                style = MaterialTheme.typography.labelMedium,
                                color = CatClaw.colors.textTertiary,
                            )
                        }
                        else -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            EmptyState(
                                icon = Icons.Default.LiveTv,
                                title = "选择一个频道",
                                description = "从左侧频道列表里选择，右栏会显示预览与播放按钮",
                                compact = true,
                            )
                        }
                    }
                }
            }
        } else {
        Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            LazyColumn(
                modifier = Modifier.widthIn(max = 1100.dp).fillMaxSize(),
                contentPadding = PaddingValues(
                    start = Space.screenH,
                    end = Space.screenH,
                    top = Space.xs,
                    bottom = Space.xl,
                ),
                verticalArrangement = Arrangement.spacedBy(Space.md),
            ) {
                if (urls.isEmpty()) {
                    item(key = "empty") {
                        AddLivePanel(
                            input = input,
                            error = error,
                            onInputChange = { input = it },
                            onSubmit = { addSource(input) },
                        )
                    }
                } else {
                    item(key = "source") {
                        LiveSourceBar(
                            urls = urls,
                            current = currentUrl,
                            mergeAll = mergeAll,
                            onToggleMerge = { mergeAll = !mergeAll },
                            onPick = {
                                mergeAll = false
                                currentUrl = it
                            },
                            onAdd = { showAdd = true },
                            onRemove = { removeCurrent() },
                        )
                    }

                    when {
                        loading -> item(key = "loading") {
                            ListSkeleton(rows = 6, thumbWidth = 40.dp)
                        }
                        error != null -> item(key = "error") {
                            ErrorState(
                                title = "直播源加载失败",
                                message = error.orEmpty(),
                                onRetry = { reloadTick++ },
                            )
                        }
                        channels.isEmpty() -> item(key = "none") {
                            EmptyState(
                                icon = Icons.Default.LiveTv,
                                title = "这个直播源没有频道",
                                description = "换一个地址，或检查订阅里的直播源是否失效",
                                actionText = "添加直播源",
                                onAction = { showAdd = true },
                            )
                        }
                        else -> {
                            selectedChannel?.let { channel ->
                                item(key = "preview") {
                                    LivePreview(
                                        channel = channel,
                                        epg = epgItems,
                                        epgLoading = epgLoading,
                                        onPlay = { playChannel(channel) },
                                        onOpenEpg = {
                                            epgDayOffset = 0
                                            showEpg = true
                                        },
                                    )
                                }
                            }

                            item(key = "filter") {
                                LiveFilterBar(
                                    query = query,
                                    onQueryChange = { query = it },
                                    favoritesOnly = favoritesOnly,
                                    favoriteCount = favorites.size,
                                    onToggleFavorites = { favoritesOnly = !favoritesOnly },
                                )
                            }

                            if (groups.size > 1) {
                                item(key = "groups") {
                                    LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                                        item(key = "all") {
                                            CatClawChip(
                                                text = "全部",
                                                trailingText = "${channels.size}",
                                                selected = selectedGroup == null,
                                                onClick = { selectedGroup = null },
                                            )
                                        }
                                        items(groups, key = { it }) { group ->
                                            CatClawChip(
                                                text = group,
                                                trailingText = "${channels.count { it.group == group }}",
                                                selected = selectedGroup == group,
                                                onClick = { selectedGroup = group },
                                            )
                                        }
                                    }
                                }
                            }

                            if (visibleChannels.isEmpty()) {
                                item(key = "filtered-none") {
                                    EmptyState(
                                        icon = Icons.Default.LiveTv,
                                        title = "没有匹配的频道",
                                        description = if (favoritesOnly) "还没有收藏频道，点频道右侧的星标收藏" else "换个关键词试试",
                                        compact = true,
                                    )
                                }
                            } else {
                                itemsIndexed(
                                    visibleChannels,
                                    key = { _, c -> "${c.group}#${c.name}#${c.url}" },
                                ) { _, channel ->
                                    ChannelRow(
                                        channel = channel,
                                        number = channels.indexOf(channel) + 1,
                                        favorite = channel.favoriteKey in favorites,
                                        selected = channel == selectedChannel,
                                        onClick = { selectedChannel = channel },
                                        onPlay = { playChannel(channel) },
                                        onToggleFavorite = {
                                            Prefs.toggleLiveFavorite(context, channel.favoriteKey)
                                            favorites = Prefs.liveFavorites(context)
                                        },
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

    if (showAdd) {
        AddLiveDialog(
            value = input,
            onValueChange = { input = it },
            onConfirm = { addSource(input) },
            onDismiss = { showAdd = false },
        )
    }

    if (showEpg) {
        val channel = selectedChannel
        EpgDialog(
            channelName = channel?.name.orEmpty(),
            items = epgItems,
            loading = epgLoading,
            dayOffset = epgDayOffset,
            onDayChange = { epgDayOffset = it },
            onDismiss = {
                showEpg = false
                // 关闭后回到今天，避免预览区停在别的日期
                epgDayOffset = 0
            },
            onReplay = channel?.let { ch ->
                { item: EpgItem -> replay(ch, item) }
            },
        )
    }
}

/** 把节目起止时间代进 catchup-source；模板无占位符时按 `?start=&end=` 追加。 */
private fun buildReplayUrl(channel: LiveChannel, item: EpgItem): String? {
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

/** 搜索 + 收藏筛选。 */
@Composable
private fun LiveFilterBar(
    query: String,
    onQueryChange: (String) -> Unit,
    favoritesOnly: Boolean,
    favoriteCount: Int,
    onToggleFavorites: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Space.sm),
    ) {
        Row(
            modifier = Modifier
                .weight(1f)
                .height(40.dp)
                .clip(RoundedCornerShape(10.dp))
                .background(colors.surfaceSunken)
                .border(1.dp, colors.hairline, RoundedCornerShape(10.dp))
                .padding(horizontal = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                Icons.Default.Search,
                contentDescription = null,
                tint = colors.textTertiary,
                modifier = Modifier.size(16.dp),
            )
            Spacer(Modifier.width(6.dp))
            BasicTextField(
                value = query,
                onValueChange = onQueryChange,
                modifier = Modifier.weight(1f),
                singleLine = true,
                textStyle = MaterialTheme.typography.bodySmall.copy(color = colors.textPrimary),
                cursorBrush = SolidColor(colors.brand),
                decorationBox = { inner ->
                    Box(contentAlignment = Alignment.CenterStart) {
                        if (query.isEmpty()) {
                            Text(
                                text = "搜索频道 / 分组",
                                style = MaterialTheme.typography.bodySmall,
                                color = colors.textTertiary,
                            )
                        }
                        inner()
                    }
                },
            )
        }
        CatClawChip(
            text = "收藏",
            trailingText = "$favoriteCount",
            selected = favoritesOnly,
            onClick = onToggleFavorites,
        )
    }
}

/** 节目单弹窗：日期条 + 按时间列出节目，正在播出的高亮（仅今天）。 */
@Composable
private fun EpgDialog(
    channelName: String,
    items: List<EpgItem>,
    loading: Boolean,
    dayOffset: Int,
    onDayChange: (Int) -> Unit,
    onDismiss: () -> Unit,
    onReplay: ((EpgItem) -> Unit)? = null,
) {
    val colors = CatClaw.colors
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(Radius.lg),
        containerColor = colors.surface,
        titleContentColor = colors.textPrimary,
        title = { Text(if (channelName.isBlank()) "节目单" else "节目单 · $channelName", style = MaterialTheme.typography.titleMedium) },
        text = {
            Column {
                // 日期条：前 3 天到后 3 天（TVBox 的 7 天节目单），EPG 模板里的 {date} 跟着切换
                LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.xs)) {
                    items(EpgDayOffsets) { offset ->
                        CatClawChip(
                            text = epgDayLabel(offset),
                            selected = offset == dayOffset,
                            onClick = { if (offset != dayOffset) onDayChange(offset) },
                        )
                    }
                }
                Spacer(Modifier.height(Space.sm))
                when {
                    loading -> Text("正在加载节目单…", style = MaterialTheme.typography.bodySmall, color = colors.textSecondary)
                    items.isEmpty() -> Text(
                        text = if (dayOffset == 0) "暂无节目单" else "该日期暂无节目单",
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textSecondary,
                    )
                    else -> LazyColumn(modifier = Modifier.height(320.dp)) {
                        items(items, key = { "${it.startMs}-${it.title}" }) { item ->
                            val live = item.isLive()
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(if (live) colors.brandSoft else Color.Transparent)
                                    .padding(horizontal = 8.dp, vertical = 7.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    text = "${formatEpgTime(item.startMs)} - ${formatEpgTime(item.endMs)}",
                                    style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                                    color = if (live) colors.brand else colors.textTertiary,
                                    modifier = Modifier.width(96.dp),
                                )
                                Text(
                                    text = item.title,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = if (live) colors.brand else colors.textPrimary,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier.weight(1f),
                                )
                                if (onReplay != null && item.endMs < System.currentTimeMillis()) {
                                    TextButton(
                                        onClick = { onReplay.invoke(item) },
                                        contentPadding = PaddingValues(horizontal = 6.dp, vertical = 0.dp),
                                    ) {
                                        Text(
                                            text = "回看",
                                            style = MaterialTheme.typography.labelSmall,
                                            color = colors.brand,
                                        )
                                    }
                                }
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("关闭", color = colors.brand)
            }
        },
    )
}

/** 节目单可查看的日期：前 3 天到后 3 天。 */
private val EpgDayOffsets = (-3..3).toList()

/** 日期偏移 -> 该日的时间戳（保持当前时刻，由 EpgApi 按 GMT+8 取日期）。 */
private fun epgDayMs(offset: Int, nowMs: Long = System.currentTimeMillis()): Long =
    nowMs + offset * 24L * 60 * 60 * 1000

/**
 * EPG 查询用的频道名，对齐 TVBox 的 `getFirstPartBeforeSpace` + `normalizeEpgChannelName`：
 * 取第一个空格前的部分、去掉清晰度括号，CCTV 台统一成 CCTV1 / CCTV5+ 这类紧凑写法。
 */
private fun epgQueryName(name: String): String {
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
private fun epgDayLabel(offset: Int, nowMs: Long = System.currentTimeMillis()): String {
    if (offset == 0) return "今天"
    if (offset == -1) return "昨天"
    if (offset == 1) return "明天"
    val cal = java.util.Calendar.getInstance()
    cal.timeInMillis = nowMs
    cal.add(java.util.Calendar.DAY_OF_YEAR, offset)
    return SimpleDateFormat("MM-dd", Locale.US).format(cal.time)
}

private fun formatEpgTime(ms: Long): String =
    SimpleDateFormat("HH:mm", Locale.US).format(Date(ms))

@Composable
private fun AddLivePanel(
    input: String,
    error: String?,
    onInputChange: (String) -> Unit,
    onSubmit: () -> Unit,
) {
    val colors = CatClaw.colors
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = Space.lg)
            .clip(RoundedCornerShape(18.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(18.dp))
            .padding(Space.lg),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(
                modifier = Modifier
                    .size(40.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(colors.brandSoft),
                contentAlignment = Alignment.Center,
            ) {
                Icon(Icons.Default.LiveTv, contentDescription = null, tint = colors.brand, modifier = Modifier.size(20.dp))
            }
            Spacer(Modifier.width(Space.md))
            Column {
                Text(
                    text = "添加直播源",
                    style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
                    color = colors.textPrimary,
                )
                Text(
                    text = "支持 M3U / M3U8 / TVBox 直播 txt",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        Spacer(Modifier.height(Space.md))
        Text(
            text = "订阅里自带的直播源会自动同步到这里；也可以手动粘贴一条直播源地址，频道只保存在本机。",
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
        )
        Spacer(Modifier.height(Space.md))
        LiveUrlField(
            value = input,
            onValueChange = onInputChange,
            onSubmit = onSubmit,
        )
        if (!error.isNullOrBlank()) {
            Spacer(Modifier.height(Space.sm))
            Text(
                text = error,
                style = MaterialTheme.typography.labelSmall,
                color = colors.danger,
            )
        }
        Spacer(Modifier.height(Space.md))
        PrimaryButton(
            text = "解析并添加",
            onClick = onSubmit,
            modifier = Modifier.fillMaxWidth(),
        )
    }
}

@Composable
private fun LiveUrlField(
    value: String,
    onValueChange: (String) -> Unit,
    onSubmit: () -> Unit,
) {
    val colors = CatClaw.colors
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = Modifier
            .fillMaxWidth()
            .height(44.dp)
            .clip(RoundedCornerShape(10.dp))
            .background(colors.surfaceSunken)
            .border(1.dp, colors.hairline, RoundedCornerShape(10.dp)),
        singleLine = true,
        textStyle = MaterialTheme.typography.bodySmall.copy(color = colors.textPrimary),
        cursorBrush = SolidColor(colors.brand),
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
        keyboardActions = KeyboardActions(onDone = { onSubmit() }),
        decorationBox = { inner ->
            Box(
                modifier = Modifier.fillMaxSize().padding(horizontal = 12.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) {
                    Text(
                        text = "https://example.com/live.m3u",
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textTertiary,
                    )
                }
                inner()
            }
        },
    )
}

@Composable
private fun LiveSourceBar(
    urls: List<String>,
    current: String?,
    mergeAll: Boolean,
    onToggleMerge: () -> Unit,
    onPick: (String) -> Unit,
    onAdd: () -> Unit,
    onRemove: () -> Unit,
) {
    val colors = CatClaw.colors
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(14.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(14.dp))
            .padding(horizontal = 12.dp, vertical = 10.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "直播源",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 1.4.sp,
                ),
                color = colors.textTertiary,
                modifier = Modifier.weight(1f),
            )
            IconButton(onClick = onAdd) {
                Icon(Icons.Default.Add, contentDescription = "添加", tint = colors.textSecondary, modifier = Modifier.size(18.dp))
            }
            IconButton(onClick = onRemove, enabled = !mergeAll) {
                Icon(
                    Icons.Default.DeleteOutline,
                    contentDescription = "移除当前源",
                    tint = colors.textTertiary.copy(alpha = if (mergeAll) 0.35f else 1f),
                    modifier = Modifier.size(18.dp),
                )
            }
        }
        LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
            if (urls.size > 1) {
                item(key = "__all__") {
                    CatClawChip(
                        text = "全部源",
                        trailingText = "${urls.size}",
                        selected = mergeAll,
                        onClick = onToggleMerge,
                    )
                }
            }
            items(urls, key = { it }) { url ->
                CatClawChip(
                    text = hostOf(url),
                    selected = !mergeAll && url == current,
                    onClick = { onPick(url) },
                )
            }
        }
    }
}

@Composable
private fun LivePreview(
    channel: LiveChannel,
    epg: List<EpgItem>,
    epgLoading: Boolean,
    onPlay: () -> Unit,
    onOpenEpg: () -> Unit,
    modifier: Modifier = Modifier,
    tall: Boolean = false,
) {
    val colors = CatClaw.colors
    Box(
        modifier = modifier
            .then(
                if (tall) Modifier.fillMaxSize()
                else Modifier.fillMaxWidth().height(if (channel.logo.isNullOrBlank()) 150.dp else 190.dp)
            )
            .clip(RoundedCornerShape(18.dp))
            .background(
                Brush.linearGradient(
                    listOf(colors.brandSoft, colors.surface),
                )
            )
            .border(1.dp, colors.hairline, RoundedCornerShape(18.dp)),
    ) {
        if (!channel.logo.isNullOrBlank()) {
            CoverImage(
                url = channel.logo,
                contentDescription = channel.name,
                modifier = Modifier.fillMaxSize(),
                contentScale = ContentScale.Crop,
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.verticalGradient(
                            0.3f to Color.Transparent,
                            1f to Color(0xE607080C),
                        )
                    ),
            )
        }
        Row(
            modifier = Modifier
                .align(Alignment.TopStart)
                .padding(12.dp)
                .clip(RoundedCornerShape(5.dp))
                .background(colors.danger)
                .padding(horizontal = 7.dp, vertical = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                modifier = Modifier
                    .size(5.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(Color.White),
            )
            Spacer(Modifier.width(5.dp))
            Text(
                text = "LIVE",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.ExtraBold,
                ),
                color = Color.White,
            )
        }
        Column(
            modifier = Modifier
                .align(Alignment.BottomStart)
                .fillMaxWidth()
                .padding(14.dp),
        ) {
            Text(
                text = channel.name,
                style = MaterialTheme.typography.titleLarge.copy(fontWeight = FontWeight.ExtraBold),
                color = Color.White,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = channel.group,
                style = MaterialTheme.typography.labelSmall,
                color = Color.White.copy(alpha = 0.72f),
                maxLines = 1,
            )
            val current = epg.firstOrNull { it.isLive() }
            Spacer(Modifier.height(4.dp))
            Text(
                text = when {
                    current != null -> "正在播出：${current.title}"
                    epgLoading -> "节目单加载中…"
                    epg.isNotEmpty() -> "暂无正在播出的节目"
                    else -> "暂无节目单"
                },
                style = MaterialTheme.typography.bodySmall,
                color = Color.White.copy(alpha = 0.86f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (current != null) {
                Spacer(Modifier.height(4.dp))
                LinearProgressIndicator(
                    progress = { current.progress() },
                    modifier = Modifier.fillMaxWidth().height(2.dp),
                    color = colors.brand,
                    trackColor = Color.White.copy(alpha = 0.24f),
                )
            }
            if (epg.isNotEmpty()) {
                Text(
                    text = "查看节目单",
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.72f),
                    modifier = Modifier
                        .clip(RoundedCornerShape(6.dp))
                        .focusRing(RoundedCornerShape(6.dp), scaleOnFocus = false)
                        .clickable(onClick = onOpenEpg)
                        .padding(vertical = 4.dp),
                )
            }
            Spacer(Modifier.height(Space.sm))
            PrimaryButton(
                text = "播放频道",
                icon = Icons.Default.PlayArrow,
                onClick = onPlay,
                height = Sizes.buttonSmall,
            )
        }
    }
}

@Composable
private fun ChannelRow(
    channel: LiveChannel,
    number: Int,
    favorite: Boolean,
    selected: Boolean,
    onClick: () -> Unit,
    onPlay: () -> Unit,
    onToggleFavorite: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(if (selected) colors.brandSoft else colors.surface)
            .border(
                1.dp,
                if (selected) colors.brand.copy(alpha = 0.36f) else colors.hairline,
                RoundedCornerShape(12.dp),
            )
            .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(24.dp)
                .clip(RoundedCornerShape(7.dp))
                .background(if (selected) colors.brand.copy(alpha = 0.18f) else colors.surfaceElevated),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text = "$number",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold,
                ),
                color = if (selected) colors.brand else colors.textTertiary,
            )
        }
        Spacer(Modifier.width(10.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = channel.name,
                style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                color = if (selected) colors.textPrimary else colors.textSecondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = channel.group,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
            )
        }
        IconButton(onClick = onToggleFavorite) {
            Icon(
                imageVector = if (favorite) Icons.Default.Star else Icons.Default.StarBorder,
                contentDescription = if (favorite) "取消收藏" else "收藏频道",
                tint = if (favorite) colors.brand else colors.textTertiary,
                modifier = Modifier.size(19.dp),
            )
        }
        IconButton(onClick = onPlay) {
            Icon(
                Icons.Default.PlayArrow,
                contentDescription = "播放 ${channel.name}",
                tint = colors.brand,
                modifier = Modifier.size(20.dp),
            )
        }
    }
}

@Composable
private fun AddLiveDialog(
    value: String,
    onValueChange: (String) -> Unit,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(Radius.lg),
        containerColor = CatClaw.colors.surface,
        titleContentColor = CatClaw.colors.textPrimary,
        title = { Text("添加直播源", style = MaterialTheme.typography.titleMedium) },
        text = {
            Column {
                Text(
                    text = "粘贴 M3U / M3U8 / TVBox 直播 txt 地址",
                    style = MaterialTheme.typography.bodySmall,
                    color = CatClaw.colors.textSecondary,
                )
                Spacer(Modifier.height(Space.sm))
                LiveUrlField(value = value, onValueChange = onValueChange, onSubmit = onConfirm)
            }
        },
        confirmButton = {
            PrimaryButton(text = "添加", onClick = onConfirm)
        },
        dismissButton = {
            com.catclaw.video.ui.components.SecondaryButton(text = "取消", onClick = onDismiss)
        },
    )
}

private fun hostOf(url: String): String =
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

/**
 * 播放页的「逻辑频道」：同名同分组的多条地址合并为一个频道的多条线路，
 * 对齐 TVBox `LiveChannelItem.channelUrls / sourceIndex`。
 */
private data class LiveEntry(
    val name: String,
    val group: String,
    val sources: List<LiveChannel>,
)

/** 扁平频道列表 → 逻辑频道（保留首次出现顺序）。 */
private fun buildLiveEntries(channels: List<LiveChannel>): List<LiveEntry> {
    val map = LinkedHashMap<String, MutableList<LiveChannel>>()
    channels.forEach { ch ->
        map.getOrPut("${ch.group}#${ch.name}") { mutableListOf() }.add(ch)
    }
    return map.values.map { list -> LiveEntry(list.first().name, list.first().group, list) }
}

/**
 * 直播播放页：HLS 直连 + 节目单 + 上一个/下一个频道。
 */
@Composable
fun LivePlayerScreen(
    container: AppContainer,
    initialTitle: String,
    initialUrl: String,
    channels: List<LiveChannel>,
    initialIndex: Int,
    onBack: () -> Unit,
) {
    val context = LocalContext.current
    /** 逻辑频道（同名多条地址 → 多线路）。 */
    val entries = remember(channels) { buildLiveEntries(channels) }
    fun flatToEntry(flat: Int): Int {
        val ch = channels.getOrNull(flat) ?: return 0
        return entries.indexOfFirst { it.group == ch.group && it.name == ch.name }
            .coerceAtLeast(0)
    }
    var index by remember(entries) {
        mutableIntStateOf(flatToEntry(initialIndex.coerceIn(0, (channels.size - 1).coerceAtLeast(0))))
    }
    /** 当前频道的线路下标（TVBox 的 sourceIndex）。 */
    var sourceIndex by remember(entries) { mutableIntStateOf(0) }
    val entry = entries.getOrNull(index)
    val title = entry?.name ?: initialTitle
    val source = entry?.sources?.getOrNull(sourceIndex)
    /** 从节目单点「回看」后临时播放的回看地址。 */
    var replayUrl by remember { mutableStateOf<String?>(null) }
    val url = replayUrl ?: source?.url ?: initialUrl
    /** 数字键换台的缓冲（多位数，2.5s 后生效）。 */
    var numberBuffer by remember { mutableStateOf("") }
    /** 左右切线路时的短提示。 */
    var sourceHint by remember { mutableStateOf<String?>(null) }
    var showChannelList by remember { mutableStateOf(false) }
    val reverseKeys = remember { Prefs.liveChannelReverse(context) }
    /** TVBox LIVE_CROSS_GROUP：分组边界继续切台时跳到相邻分组。 */
    val crossGroup = remember { Prefs.liveCrossGroup(context) }
    /** TVBox LIVE_CONNECT_TIMEOUT：准备/缓冲超过该秒数仍无画面则自动换源。 */
    val connectTimeoutSec = remember { Prefs.liveConnectTimeoutSeconds(context) }
    val liveScope = rememberCoroutineScope()
    /** 当前频道已经因超时切过几次线路（换频道时归零）。 */
    var sourceTries by remember { mutableIntStateOf(0) }

    fun switchEntry(newIndex: Int) {
        if (entries.isEmpty()) return
        val target = ((newIndex % entries.size) + entries.size) % entries.size
        index = target
        sourceIndex = 0
        replayUrl = null
        sourceTries = 0
        Prefs.setLiveLastChannel(context, entries[target].name)
    }

    /**
     * 上下键换台（TVBox getNextChannel）：
     * 先在同一分组内前后移动；到分组首尾时，开启跨分组则跳到相邻分组
     * （下一个 = 新分组第一条，上一个 = 新分组最后一条），否则在本组内循环。
     */
    fun switchChannelBy(delta: Int) {
        if (entries.size <= 1) return
        val current = entries.getOrNull(index) ?: return
        val groupIndices = entries.indices.filter { entries[it].group == current.group }
        if (groupIndices.isEmpty()) {
            switchEntry(index + delta)
            return
        }
        val posInGroup = groupIndices.indexOf(index).coerceAtLeast(0)
        val nextPos = posInGroup + delta
        if (nextPos in groupIndices.indices) {
            switchEntry(groupIndices[nextPos])
            return
        }
        if (crossGroup) {
            val groups = entries.map { it.group }.distinct()
            if (groups.size > 1) {
                val groupIndex = groups.indexOf(current.group)
                val step = if (delta > 0) 1 else -1
                val targetGroup = groups[((groupIndex + step) % groups.size + groups.size) % groups.size]
                val targetIndices = entries.indices.filter { entries[it].group == targetGroup }
                if (targetIndices.isNotEmpty()) {
                    switchEntry(if (delta > 0) targetIndices.first() else targetIndices.last())
                    return
                }
            }
        }
        switchEntry(if (delta > 0) groupIndices.first() else groupIndices.last())
    }

    fun switchSource(delta: Int) {
        val e = entry ?: return
        if (e.sources.size <= 1) {
            sourceHint = "当前频道只有 1 条线路"
            return
        }
        sourceIndex = ((sourceIndex + delta) % e.sources.size + e.sources.size) % e.sources.size
        replayUrl = null
        sourceHint = "线路 ${sourceIndex + 1}/${e.sources.size}"
    }

    var playerError by remember { mutableStateOf<String?>(null) }
    var epgItems by remember { mutableStateOf<List<EpgItem>>(emptyList()) }
    var epgLoading by remember { mutableStateOf(false) }
    var showEpg by remember { mutableStateOf(false) }
    /** 节目单查看的日期偏移（0 = 今天），与直播页一致。 */
    var epgDayOffset by remember { mutableIntStateOf(0) }
    /** 直播信息叠加（TVBox LIVE_SHOW_TIME / LIVE_SHOW_NET_SPEED / LIVE_SHOW_RESOLUTION）。 */
    val showLiveTime = remember { Prefs.liveShowTime(context) }
    val showLiveSpeed = remember { Prefs.liveShowSpeed(context) }
    val showLiveResolution = remember { Prefs.liveShowResolution(context) }
    var liveClock by remember { mutableStateOf(formatLiveClock()) }
    var liveSpeedBps by remember { mutableLongStateOf(0L) }
    var liveVideoSize by remember { mutableStateOf(IntSize.Zero) }

    // 全屏朝向：电视/盒子恒横屏；手机按直播画面方向（频道基本都是横屏 → 转横屏）
    val liveActivity = remember(context) { context.findHostActivity() }
    LaunchedEffect(liveVideoSize) {
        val act = liveActivity ?: return@LaunchedEffect
        val portrait = if (liveVideoSize.width > 0 && liveVideoSize.height > 0) {
            liveVideoSize.height > liveVideoSize.width
        } else {
            null
        }
        val target = fullscreenOrientation(context, portrait) ?: return@LaunchedEffect
        if (act.requestedOrientation != target) act.requestedOrientation = target
    }
    DisposableEffect(Unit) {
        onDispose {
            liveActivity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
    }

    // 直播全屏：状态栏和导航栏都收起（滑动可临时唤出）；退出后按横竖屏策略恢复
    DisposableEffect(Unit) {
        (liveActivity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(true)
        onDispose {
            (liveActivity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(false)
        }
    }

    // 数字键 2.5s 后生效（TVBox numericKeyDown），超范围回到当前频道
    LaunchedEffect(numberBuffer) {
        if (numberBuffer.isEmpty()) return@LaunchedEffect
        delay(2500)
        val n = numberBuffer.toIntOrNull()
        numberBuffer = ""
        if (n != null && n in 1..entries.size) switchEntry(n - 1)
    }
    LaunchedEffect(sourceHint) {
        if (sourceHint != null) {
            delay(1500)
            sourceHint = null
        }
    }

    // 电视遥控器：CH+/- 切台、数字键换台、上下切台、左右切源、确定键呼出频道列表
    val liveKeyHandler = rememberUpdatedState<(Int) -> Boolean> { keyCode ->
        if (showEpg || showChannelList || entries.isEmpty()) {
            false
        } else {
            when {
                keyCode in KeyEvent.KEYCODE_0..KeyEvent.KEYCODE_9 -> {
                    numberBuffer += (keyCode - KeyEvent.KEYCODE_0).toString()
                    true
                }
                keyCode in KeyEvent.KEYCODE_NUMPAD_0..KeyEvent.KEYCODE_NUMPAD_9 -> {
                    numberBuffer += (keyCode - KeyEvent.KEYCODE_NUMPAD_0).toString()
                    true
                }
                keyCode == KeyEvent.KEYCODE_DPAD_UP -> {
                    switchChannelBy(if (reverseKeys) -1 else 1)
                    true
                }
                keyCode == KeyEvent.KEYCODE_DPAD_DOWN -> {
                    switchChannelBy(if (reverseKeys) 1 else -1)
                    true
                }
                keyCode == KeyEvent.KEYCODE_DPAD_LEFT -> {
                    switchSource(-1)
                    true
                }
                keyCode == KeyEvent.KEYCODE_DPAD_RIGHT -> {
                    switchSource(1)
                    true
                }
                keyCode == KeyEvent.KEYCODE_DPAD_CENTER || keyCode == KeyEvent.KEYCODE_ENTER -> {
                    showChannelList = true
                    true
                }
                else -> false
            }
        }
    }
    DisposableEffect(Unit) {
        TvKeyRouter.onChannelSwitch = { delta ->
            switchChannelBy(delta)
            true
        }
        TvKeyRouter.onLiveKey = { keyCode -> liveKeyHandler.value(keyCode) }
        onDispose {
            TvKeyRouter.onChannelSwitch = null
            TvKeyRouter.onLiveKey = null
        }
    }

    val epgTemplate = Prefs.epgUrl(context).ifBlank {
        container.epgTemplate ?: EpgApi.DEFAULT_TEMPLATE
    }

    val player = remember(url) {
        ExoPlayer.Builder(context)
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(C.USAGE_MEDIA)
                    .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                    .build(),
                true,
            )
            .build()
            .apply {
                val dataSource = DefaultHttpDataSource.Factory()
                    .setUserAgent("okhttp/4.12.0")
                    .setAllowCrossProtocolRedirects(true)
                setMediaSource(
                    HlsMediaSource.Factory(dataSource)
                        .createMediaSource(MediaItem.fromUri(url))
                )
                prepare()
                playWhenReady = true
            }
    }

    LaunchedEffect(title, epgTemplate, epgDayOffset) {
        epgLoading = true
        epgItems = EpgApi.load(epgTemplate, epgQueryName(title), epgDayMs(epgDayOffset))
        epgLoading = false
    }

    LaunchedEffect(url) {
        playerError = null
    }

    // 直播信息叠加：时间每秒刷新；网速由播放器带宽估计回调更新（ExoPlayer 无 TCP 实时速度）
    LaunchedEffect(showLiveTime) {
        if (!showLiveTime) return@LaunchedEffect
        while (true) {
            liveClock = formatLiveClock()
            delay(1000)
        }
    }

    DisposableEffect(player) {
        var timeoutJob: Job? = null
        /** 准备/缓冲计时：超时后先换同频道线路，线路用完再换台（TVBox 超时换源）。 */
        fun armConnectTimeout() {
            timeoutJob?.cancel()
            timeoutJob = liveScope.launch {
                delay(connectTimeoutSec * 1000L)
                val current = entry ?: return@launch
                if (current.sources.size > 1 && sourceTries < current.sources.size - 1) {
                    sourceTries++
                    sourceHint = "超时，切换线路 ${sourceIndex + 2}/${current.sources.size}"
                    switchSource(1)
                } else {
                    sourceTries = 0
                    if (entries.size > 1) {
                        sourceHint = "超时，切换频道"
                        switchChannelBy(if (reverseKeys) -1 else 1)
                    } else {
                        // 只有一条流可换：重新准备，避免一直卡在缓冲
                        player.prepare()
                    }
                }
            }
        }

        val listener = object : Player.Listener {
            override fun onPlayerError(error: PlaybackException) {
                timeoutJob?.cancel()
                playerError = "直播流播放失败：${error.errorCodeName}"
            }

            override fun onPlaybackStateChanged(playbackState: Int) {
                when (playbackState) {
                    Player.STATE_BUFFERING -> armConnectTimeout()
                    Player.STATE_READY -> {
                        timeoutJob?.cancel()
                        timeoutJob = null
                        sourceTries = 0
                    }
                    else -> timeoutJob?.cancel()
                }
            }

            override fun onVideoSizeChanged(videoSize: VideoSize) {
                liveVideoSize = IntSize(videoSize.width, videoSize.height)
            }
        }
        val analytics = object : AnalyticsListener {
            override fun onBandwidthEstimate(
                eventTime: AnalyticsListener.EventTime,
                sourceId: Int,
                bitrateEstimate: Long,
                totalBytesLoaded: Long,
            ) {
                liveSpeedBps = if (bitrateEstimate > 0) bitrateEstimate / 8 else 0L
            }
        }
        player.addListener(listener)
        player.addAnalyticsListener(analytics)
        // prepare() 在 remember 里已经调用：监听器挂载时可能已经错过 BUFFERING 事件，
        // 这里补一次当前状态判断，否则首条流卡住时超时换源永远不会启动。
        when (player.playbackState) {
            Player.STATE_BUFFERING -> armConnectTimeout()
            Player.STATE_READY -> sourceTries = 0
        }
        onDispose {
            timeoutJob?.cancel()
            player.removeAnalyticsListener(analytics)
            player.removeListener(listener)
            player.release()
        }
    }

    // 锁屏 / 切后台暂停直播，避免后台继续出声
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        player.pause()
    }

    Box(modifier = Modifier.fillMaxSize().background(Color.Black)) {
        AndroidView(
            factory = { ctx ->
                createPlayerView(ctx).apply {
                    this.player = player
                    useController = true
                    resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                    setShowBuffering(PlayerView.SHOW_BUFFERING_WHEN_PLAYING)
                }
            },
            modifier = Modifier.fillMaxSize(),
        )
        Row(
            modifier = Modifier
                .align(Alignment.TopStart)
                .fillMaxWidth()
                .statusBarsPadding()
                .padding(Space.md),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(
                modifier = Modifier
                    .size(38.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(Color.Black.copy(alpha = 0.55f)),
                contentAlignment = Alignment.Center,
            ) {
                IconButton(
                    onClick = onBack,
                    modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                ) {
                    Icon(
                        Icons.AutoMirrored.Filled.ArrowBack,
                        contentDescription = "返回",
                        tint = Color.White,
                        modifier = Modifier.size(20.dp),
                    )
                }
            }
            Spacer(Modifier.width(Space.sm))
            val current = epgItems.firstOrNull { it.isLive() }
            Column(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(8.dp))
                    .background(Color.Black.copy(alpha = 0.5f))
                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                    .clickable(enabled = epgItems.isNotEmpty()) {
                        epgDayOffset = 0
                        showEpg = true
                    }
                    .padding(horizontal = 10.dp, vertical = 6.dp),
            ) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.labelLarge,
                    color = Color.White,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    text = buildString {
                        append('#').append(index + 1)
                        entry?.takeIf { it.sources.size > 1 }?.let {
                            append(" · 线路 ").append(sourceIndex + 1)
                                .append('/').append(it.sources.size)
                        }
                        append(" · ")
                        append(
                            when {
                                current != null ->
                                    "${formatEpgTime(current.startMs)} ${current.title}"
                                epgLoading -> "节目单加载中…"
                                epgItems.isNotEmpty() -> "点击查看节目单"
                                else -> "直播"
                            }
                        )
                    },
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.7f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (current != null) {
                    Spacer(Modifier.height(3.dp))
                    LinearProgressIndicator(
                        progress = { current.progress() },
                        modifier = Modifier.fillMaxWidth().height(2.dp),
                        color = CatClaw.colors.brand,
                        trackColor = Color.White.copy(alpha = 0.2f),
                    )
                }
            }
            if (entries.size > 1) {
                Spacer(Modifier.width(Space.xs))
                IconButton(
                    onClick = { switchChannelBy(-1) },
                    modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                ) {
                    Icon(
                        Icons.Default.ChevronLeft,
                        contentDescription = "上一个频道",
                        tint = Color.White.copy(alpha = 0.9f),
                    )
                }
                IconButton(
                    onClick = { switchChannelBy(1) },
                    modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                ) {
                    Icon(
                        Icons.Default.ChevronRight,
                        contentDescription = "下一个频道",
                        tint = Color.White.copy(alpha = 0.9f),
                    )
                }
            }
        }
        // TVBox 直播右上角状态：时间 / 网速 / 分辨率
        if (numberBuffer.isEmpty() && (showLiveTime || showLiveSpeed || showLiveResolution)) {
            Column(
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .statusBarsPadding()
                    .padding(top = 64.dp, end = 12.dp)
                    .clip(RoundedCornerShape(8.dp))
                    .background(Color.Black.copy(alpha = 0.5f))
                    .padding(horizontal = 8.dp, vertical = 4.dp),
                horizontalAlignment = Alignment.End,
            ) {
                if (showLiveTime) {
                    Text(
                        text = liveClock,
                        style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                        color = Color.White,
                    )
                }
                if (showLiveSpeed) {
                    Text(
                        text = formatLiveSpeed(liveSpeedBps),
                        style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                        color = Color.White.copy(alpha = 0.85f),
                    )
                }
                if (showLiveResolution && liveVideoSize.width > 0 && liveVideoSize.height > 0) {
                    Text(
                        text = "${liveVideoSize.width} x ${liveVideoSize.height}",
                        style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                        color = Color.White.copy(alpha = 0.85f),
                    )
                }
            }
        }
        // 数字键换台：右上角显示输入与目标频道（TVBox numericKeyDown）
        if (numberBuffer.isNotEmpty()) {
            val target = numberBuffer.toIntOrNull()?.takeIf { it in 1..entries.size }
            Column(
                modifier = Modifier
                    .align(Alignment.TopEnd)
                    .statusBarsPadding()
                    .padding(Space.md)
                    .clip(RoundedCornerShape(Radius.md))
                    .background(Color.Black.copy(alpha = 0.72f))
                    .padding(horizontal = Space.lg, vertical = Space.md),
                horizontalAlignment = Alignment.End,
            ) {
                Text(
                    text = numberBuffer,
                    style = MaterialTheme.typography.displaySmall,
                    color = CatClaw.colors.brand,
                )
                Text(
                    text = target?.let { "→ ${entries[it - 1].name}" } ?: "无此频道",
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White,
                )
            }
        }
        sourceHint?.let { hint ->
            Text(
                text = hint,
                style = MaterialTheme.typography.labelMedium,
                color = Color.White,
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .padding(bottom = 118.dp)
                    .clip(RoundedCornerShape(7.dp))
                    .background(Color.Black.copy(alpha = 0.68f))
                    .padding(horizontal = 12.dp, vertical = 6.dp),
            )
        }
        playerError?.let { msg ->
            Text(
                text = msg,
                style = MaterialTheme.typography.labelSmall,
                color = Color.White.copy(alpha = 0.8f),
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .padding(bottom = 84.dp)
                    .clip(RoundedCornerShape(7.dp))
                    .background(Color.Black.copy(alpha = 0.6f))
                    .padding(horizontal = 10.dp, vertical = 5.dp),
            )
        }
    }

    if (showChannelList) {
        LiveChannelListDialog(
            entries = entries,
            currentIndex = index,
            onPick = { picked ->
                switchEntry(picked)
                showChannelList = false
            },
            onDismiss = { showChannelList = false },
        )
    }

    if (showEpg) {
        EpgDialog(
            channelName = title,
            items = epgItems,
            loading = epgLoading,
            dayOffset = epgDayOffset,
            onDayChange = { epgDayOffset = it },
            onDismiss = {
                showEpg = false
                // 关闭后回到今天，避免预览区停在别的日期
                epgDayOffset = 0
            },
            onReplay = source?.takeIf { !it.catchupSource.isNullOrBlank() }?.let { ch ->
                { item: EpgItem ->
                    buildReplayUrl(ch, item)?.let {
                        replayUrl = it
                        showEpg = false
                    }
                }
            },
        )
    }
}

/**
 * 频道列表浮层（TVBox 确定键呼出的左侧频道列表）：
 * 分组切换 + 全局频道号，选中即切换。
 */
@Composable
private fun LiveChannelListDialog(
    entries: List<LiveEntry>,
    currentIndex: Int,
    onPick: (Int) -> Unit,
    onDismiss: () -> Unit,
) {
    val groups = remember(entries) { entries.map { it.group }.distinct() }
    var group by remember { mutableStateOf(entries.getOrNull(currentIndex)?.group) }
    val shown = remember(entries, group) {
        entries.withIndex().filter { group == null || it.value.group == group }
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        shape = RoundedCornerShape(Radius.lg),
        containerColor = CatClaw.colors.surface,
        titleContentColor = CatClaw.colors.textPrimary,
        title = { Text("频道列表（${entries.size}）") },
        text = {
            Column {
                if (groups.size > 1) {
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.xs)) {
                        item(key = "all") {
                            CatClawChip(
                                text = "全部",
                                selected = group == null,
                                onClick = { group = null },
                            )
                        }
                        items(groups) { g ->
                            CatClawChip(
                                text = g,
                                selected = group == g,
                                onClick = { group = g },
                            )
                        }
                    }
                    Spacer(Modifier.height(Space.sm))
                }
                LazyColumn(modifier = Modifier.heightIn(max = 400.dp)) {
                    items(shown, key = { it.index }) { (i, e) ->
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(Radius.sm))
                                .background(
                                    if (i == currentIndex) {
                                        CatClaw.colors.brand.copy(alpha = 0.12f)
                                    } else {
                                        Color.Transparent
                                    }
                                )
                                .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
                                .clickable { onPick(i) }
                                .padding(horizontal = Space.sm, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                text = "${i + 1}",
                                style = MaterialTheme.typography.labelMedium,
                                color = if (i == currentIndex) CatClaw.colors.brand
                                else CatClaw.colors.textTertiary,
                                modifier = Modifier.width(34.dp),
                            )
                            Text(
                                text = e.name,
                                style = MaterialTheme.typography.bodyMedium,
                                color = if (i == currentIndex) CatClaw.colors.brand
                                else CatClaw.colors.textPrimary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.weight(1f),
                            )
                            if (e.sources.size > 1) {
                                Text(
                                    text = "${e.sources.size} 源",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) {
                Text("关闭", color = CatClaw.colors.textSecondary)
            }
        },
    )
}

/** 直播叠加的时间文本（TVBox showTime 的 HH:mm）。 */
private fun formatLiveClock(): String = SimpleDateFormat("HH:mm", Locale.US).format(Date())

/** 直播叠加的网速文本。 */
private fun formatLiveSpeed(bps: Long): String = when {
    bps <= 0 -> "0 KB/s"
    bps < 1024 -> "$bps B/s"
    bps < 1024 * 1024 -> String.format(Locale.US, "%.1f KB/s", bps / 1024.0)
    else -> String.format(Locale.US, "%.1f MB/s", bps / (1024.0 * 1024.0))
}