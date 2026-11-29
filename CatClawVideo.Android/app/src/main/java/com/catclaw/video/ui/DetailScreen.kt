package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.itemsIndexed as listItemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.Fullscreen
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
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
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.ui.PlayerView
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.provider.PlayUrlSniffer
import com.catclaw.video.data.provider.WebPlaybackResolver
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.PosterThumb
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.RoundIconButton
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.episodeLabel
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.episodeColumns
import com.catclaw.video.ui.theme.rememberWidthClass
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 详情页：大图头部 + 线路 + 剧集。
 *
 * <p>头部按原型做「背景大图 + 海报 + 评分/标签 + 播放按钮」；下方是播放列表。
 * 命中历史记录时主按钮变成「继续观看」，并高亮上次那一集。</p>
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DetailScreen(
    container: AppContainer,
    item: VodItem,
    onBack: () -> Unit,
    onPlay: (VodItem, VodPlaySource, VodEpisode, Int, Long) -> Unit,
) {
    val colors = CatClaw.colors
    val context = androidx.compose.ui.platform.LocalContext.current
    val scope = rememberCoroutineScope()
    val widthClass = rememberWidthClass()
    val wide = widthClass != com.catclaw.video.ui.theme.WidthClass.Compact
    val columns = widthClass.episodeColumns

    var sources by remember { mutableStateOf<List<VodPlaySource>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    var selectedSourceIndex by remember { mutableIntStateOf(0) }
    var favorite by remember { mutableStateOf(false) }
    var resume by remember { mutableStateOf<VideoDatabase.HistoryRow?>(null) }
    var resumeEpisodeIndex by remember { mutableIntStateOf(-1) }
    /** 详情页内嵌播放器当前选中的集。 */
    var selectedEpisodeIndex by remember { mutableIntStateOf(0) }
    /** 每次点播放/换集自增，驱动内嵌播放器起播。 */
    var playSignal by remember { mutableIntStateOf(0) }

    val currentSource = sources.getOrNull(selectedSourceIndex)
    val episodes = currentSource?.episodes.orEmpty()
    val resumeEpisode = episodes.getOrNull(resumeEpisodeIndex)

    /**
     * 选集/播放：开预览时起内嵌播放器，关预览（TVBox SHOW_PREVIEW=false）时直接进全屏。
     */
    fun playSelected(index: Int, startPositionMs: Long = 0L) {
        selectedEpisodeIndex = index.coerceAtLeast(0)
        if (Prefs.showPreview(context)) {
            playSignal++
        } else {
            val src = currentSource ?: return
            val ep = src.episodes.getOrNull(selectedEpisodeIndex) ?: return
            onPlay(item, src, ep, selectedEpisodeIndex, startPositionMs)
        }
    }

    suspend fun load() {
        loading = true
        message = null
        val site = container.sites.value.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            message = "找不到该条目所属的站点，可能是订阅已更换"
            loading = false
            return
        }
        val key = "${item.sourceKey}#${item.id}"
        val loaded = container.cachedPlaySources(key)
            ?: runCatching { container.repo.getPlaySources(site, item) }
                .getOrElse {
                    message = "拉取详情失败：${it.message ?: it.javaClass.simpleName}"
                    emptyList()
                }
        if (container.cachedPlaySources(key) == null && loaded.isNotEmpty()) {
            container.cachePlaySources(key, loaded)
        }
        sources = loaded
        val history = container.resumeFor(item)
        resume = history
        resumeEpisodeIndex = -1
        val lastEpisodeName = history?.episodeName
        if (!lastEpisodeName.isNullOrBlank()) {
            val sourceIdx = loaded.indexOfFirst { src ->
                src.episodes.any { it.name == lastEpisodeName }
            }
            if (sourceIdx >= 0) {
                selectedSourceIndex = sourceIdx
                resumeEpisodeIndex = loaded[sourceIdx].episodes
                    .indexOfFirst { it.name == lastEpisodeName }
            }
        }
        if (loaded.isEmpty() && message == null) message = "该站点没有返回可播放线路"
        selectedEpisodeIndex = if (resumeEpisodeIndex >= 0) resumeEpisodeIndex else 0
        loading = false
    }

    LaunchedEffect(item.sourceKey, item.id) {
        favorite = withContext(Dispatchers.IO) {
            runCatching { container.db.isFavorite(item.sourceKey, item.id) }.getOrDefault(false)
        }
        load()
    }

    fun toggleFavorite() {
        scope.launch {
            withContext(Dispatchers.IO) {
                if (favorite) {
                    container.db.removeFavorite(item.sourceKey, item.id)
                } else {
                    container.db.addFavorite(item)
                }
            }
            favorite = !favorite
        }
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = item.title,
                subtitle = item.siteName ?: "DETAIL",
                onBack = onBack,
            )
        },
    ) {
        when {
            item.action.isNotBlank() -> ActionEntryState(
                title = item.title,
                onBack = onBack,
            )

            loading -> DetailSkeleton(wide = wide)

            message != null -> ErrorState(
                title = "详情加载失败",
                message = message.orEmpty(),
                onRetry = { scope.launch { load() } },
                secondaryText = "返回",
                onSecondary = onBack,
            )

            currentSource == null || episodes.isEmpty() -> EmptyState(
                icon = Icons.Outlined.Info,
                title = "没有可播放线路",
                description = "该站点返回了空剧集，换一个片源或稍后重试",
                actionText = "重试",
                onAction = { scope.launch { load() } },
            )

            else -> {
                val source = currentSource
                Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(columns),
                        modifier = Modifier.widthIn(max = 1200.dp).fillMaxWidth(),
                        contentPadding = PaddingValues(bottom = Space.xxl),
                        horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        verticalArrangement = Arrangement.spacedBy(Space.sm),
                    ) {
                        // TVBox SHOW_PREVIEW：关闭后详情页不再加载/显示内嵌播放器
                        if (Prefs.showPreview(context)) {
                            item(span = { GridItemSpan(maxLineSpan) }, key = "player") {
                                DetailPlayer(
                                    container = container,
                                    item = item,
                                    source = source,
                                    episodeIndex = selectedEpisodeIndex.coerceIn(0, (episodes.size - 1).coerceAtLeast(0)),
                                    playSignal = playSignal,
                                    startPositionMs = if (selectedEpisodeIndex == resumeEpisodeIndex) {
                                        resume?.positionMs ?: 0L
                                    } else {
                                        0L
                                    },
                                    wide = wide,
                                    onFullscreen = { index, positionMs ->
                                        episodes.getOrNull(index)?.let { ep ->
                                            onPlay(item, source, ep, index, positionMs)
                                        }
                                    },
                                )
                            }
                        }

                        item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
                            DetailHero(
                                item = item,
                                wide = wide,
                                resumeText = resume?.let {
                                    "上次看到 ${it.episodeName.orEmpty()} · ${formatPosition(it.positionMs)}"
                                },
                                episodeName = episodes.getOrNull(
                                    if (resumeEpisode != null) resumeEpisodeIndex else 0
                                )?.name,
                                favorite = favorite,
                                onToggleFavorite = { toggleFavorite() },
                                onPlay = {
                                    val epIndex = if (resumeEpisode != null) resumeEpisodeIndex else 0
                                    val start = if (epIndex == resumeEpisodeIndex) {
                                        resume?.positionMs ?: 0L
                                    } else {
                                        0L
                                    }
                                    playSelected(epIndex, start)
                                },
                            )
                        }

                        item(span = { GridItemSpan(maxLineSpan) }, key = "episodes-title") {
                            Column(
                                modifier = Modifier.padding(
                                    start = Space.screenH,
                                    end = Space.screenH,
                                    top = Space.md,
                                ),
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text(
                                        text = "选集",
                                        style = MaterialTheme.typography.titleMedium.copy(
                                            fontWeight = FontWeight.ExtraBold,
                                        ),
                                        color = colors.textPrimary,
                                    )
                                    Spacer(Modifier.width(6.dp))
                                    Text(
                                        text = "共 ${episodes.size} 集",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = colors.textTertiary,
                                    )
                                    Spacer(Modifier.weight(1f))
                                    Text(
                                        text = source.name,
                                        style = MaterialTheme.typography.labelSmall,
                                        color = colors.textSecondary,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.widthIn(max = 128.dp),
                                    )
                                }
                                if (sources.size > 1) {
                                    Spacer(Modifier.height(6.dp))
                                    LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                                        listItemsIndexed(sources) { index, source ->
                                            CatClawChip(
                                                text = source.name,
                                                selected = index == selectedSourceIndex,
                                                trailingText = "${source.episodes.size}集",
                                                onClick = {
                                                    selectedSourceIndex = index
                                                    selectedEpisodeIndex = 0
                                                },
                                            )
                                        }
                                    }
                                }
                                Spacer(Modifier.height(6.dp))
                            }
                        }

                        itemsIndexed(episodes, key = { index, ep -> "$selectedSourceIndex#$index#${ep.name}" }) { index, ep ->
                            Box(modifier = Modifier.padding(horizontal = 6.dp)) {
                                EpisodeCell(
                                    text = episodeLabel(ep.name, index),
                                    highlighted = index == selectedEpisodeIndex,
                                    onClick = {
                                        playSelected(index)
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

/** action 入口卡误入详情页时的提示（扫码登录 / 网盘配置这类不是影片）。 */
@Composable
private fun ActionEntryState(title: String, onBack: () -> Unit) {
    val colors = CatClaw.colors
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = Space.xl, vertical = Space.huge),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text = "这是一个操作入口",
            style = MaterialTheme.typography.titleMedium,
            color = colors.textPrimary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(Space.xs))
        Text(
            text = "「$title」不是影片，请回到首页点击该入口完成登录或配置",
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(Space.lg))
        PrimaryButton(text = "返回", onClick = onBack)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun DetailHero(
    item: VodItem,
    wide: Boolean,
    resumeText: String?,
    episodeName: String?,
    favorite: Boolean,
    onToggleFavorite: () -> Unit,
    onPlay: () -> Unit,
) {
    val colors = CatClaw.colors
    val posterWidth = if (wide) 96.dp else 76.dp

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = Space.screenH, vertical = Space.sm),
    ) {
        Row(verticalAlignment = Alignment.Top) {
            Box(
                modifier = Modifier
                    .width(posterWidth)
                    .aspectRatio(Sizes.posterAspect)
                    .clip(RoundedCornerShape(10.dp))
                    .background(colors.surfaceSunken),
            ) {
                CoverImage(
                    url = item.cover,
                    contentDescription = item.title,
                    modifier = Modifier.fillMaxSize(),
                    contentScale = ContentScale.Crop,
                )
            }
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = item.title,
                    style = MaterialTheme.typography.titleLarge.copy(fontWeight = FontWeight.ExtraBold),
                    color = colors.textPrimary,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                val meta = listOfNotNull(
                    item.year?.takeIf { it.isNotBlank() },
                    item.area?.takeIf { it.isNotBlank() },
                    item.category?.takeIf { it.isNotBlank() },
                ).joinToString(" · ")
                if (meta.isNotEmpty()) {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = meta,
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textSecondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                Spacer(Modifier.height(7.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    item.remarks?.takeIf { it.isNotBlank() }?.let { remarks ->
                        Text(
                            text = remarks,
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.brand,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier
                                .widthIn(max = 132.dp)
                                .clip(RoundedCornerShape(5.dp))
                                .background(colors.brandSoft)
                                .padding(horizontal = 6.dp, vertical = 2.dp),
                        )
                        Spacer(Modifier.width(8.dp))
                    }
                    if (item.score > 0) {
                        Text(
                            text = "%.1f".format(item.score),
                            style = MaterialTheme.typography.titleMedium.copy(
                                fontFamily = FontFamily.Monospace,
                                fontWeight = FontWeight.ExtraBold,
                            ),
                            color = colors.brandSecondary,
                        )
                        Spacer(Modifier.width(3.dp))
                        Text(
                            text = "分",
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.textTertiary,
                        )
                    }
                }
                if (!resumeText.isNullOrBlank()) {
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = resumeText,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.brand,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }

        Spacer(Modifier.height(10.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            PrimaryButton(
                text = buildString {
                    append(if (resumeText.isNullOrBlank()) "播放" else "继续观看")
                    episodeName?.takeIf { it.isNotBlank() }?.let { append(" · ").append(it) }
                },
                icon = Icons.Default.PlayArrow,
                onClick = onPlay,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(8.dp))
            RoundIconButton(
                icon = if (favorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                contentDescription = if (favorite) "取消收藏" else "收藏",
                onClick = onToggleFavorite,
                tint = if (favorite) colors.brand else Color.White,
                containerColor = Color(0x66000000),
                bordered = true,
                size = 44.dp,
            )
        }
    }
}

/**
 * 详情页内嵌播放窗口：竖屏 16:9，横屏降低高度铺满，控制条支持进度/暂停/全屏。
 */
@Composable
private fun DetailPlayer(
    container: AppContainer,
    item: VodItem,
    source: VodPlaySource,
    episodeIndex: Int,
    playSignal: Int,
    startPositionMs: Long,
    wide: Boolean,
    onFullscreen: (Int, Long) -> Unit,
) {
    val colors = CatClaw.colors
    val context = LocalContext.current
    var player by remember { mutableStateOf<ExoPlayer?>(null) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }
    var preparedKey by remember { mutableStateOf<String?>(null) }
    var resolving by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var playing by remember { mutableStateOf(false) }
    var controlsVisible by remember { mutableStateOf(true) }
    var positionMs by remember { mutableLongStateOf(0L) }
    var durationMs by remember { mutableLongStateOf(0L) }
    var startSignal by remember { mutableIntStateOf(0) }
    var retrySignal by remember { mutableIntStateOf(0) }

    val episode = source.episodes.getOrNull(episodeIndex)
    val targetKey = "${source.name}#$episodeIndex"
    val subtitleScale = remember { Prefs.subtitleScale(context) }
    val subtitlePosition = remember { Prefs.subtitlePosition(context) }
    val subtitleStyle = remember { Prefs.subtitleStyle(context) }

    DisposableEffect(Unit) {
        onDispose {
            player?.release()
            player = null
            playerView?.player = null
        }
    }

    // 锁屏 / 切后台暂停，和全屏播放器一致
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        player?.pause()
    }

    LaunchedEffect(targetKey, playSignal, startSignal, retrySignal) {
        if (playSignal == 0 && startSignal == 0 && retrySignal == 0) return@LaunchedEffect
        val ep = source.episodes.getOrNull(episodeIndex) ?: return@LaunchedEffect
        val existing = player
        if (existing != null && preparedKey == targetKey) {
            existing.play()
            controlsVisible = true
            return@LaunchedEffect
        }
        val site = container.sites.value.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            error = "找不到该条目所属的站点"
            return@LaunchedEffect
        }
        resolving = true
        error = null
        try {
            var req = container.repo.resolvePlayUrl(site, item, ep)
            if (req.url.isNotBlank() && PlayUrlSniffer.looksLikeWebPage(req.url)) {
                // 与全屏播放一致：解析接口 → 静态嗅探 → WebView 网页解析
                req = WebPlaybackResolver.resolve(context, req, container.parseRules)
            }
            existing?.release()
            playerView?.player = null
            val p = buildDetailPlayer(req)
            p.playWhenReady = true
            if (startPositionMs > 3_000) p.seekTo(startPositionMs)
            p.addListener(object : Player.Listener {
                override fun onIsPlayingChanged(isPlaying: Boolean) {
                    playing = isPlaying
                }

                override fun onPlaybackStateChanged(playbackState: Int) {
                    if (playbackState == Player.STATE_READY) {
                        durationMs = p.duration.coerceAtLeast(0)
                    }
                }

                override fun onPlayerError(e: PlaybackException) {
                    error = "播放失败：${e.errorCodeName}"
                    playing = false
                }
            })
            player = p
            playerView?.player = p
            preparedKey = targetKey
        } catch (t: Throwable) {
            error = t.message ?: t.javaClass.simpleName
        } finally {
            resolving = false
        }
    }

    LaunchedEffect(playing, player) {
        while (playing) {
            positionMs = player?.currentPosition ?: 0L
            durationMs = player?.duration?.coerceAtLeast(0) ?: 0L
            delay(500)
        }
    }

    // 内嵌预览窗口位置固定，控制条常显，避免播放中无法暂停 / 进全屏

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .then(
                if (wide) Modifier.height(340.dp)
                else Modifier.aspectRatio(16f / 9f)
            )
            .background(Color.Black),
    ) {
        if (player != null) {
            AndroidView(
                factory = { ctx ->
                    PlayerView(ctx).apply {
                        useController = false
                        setBackgroundColor(android.graphics.Color.BLACK)
                        applySubtitleStyle(this, subtitleScale, subtitlePosition, subtitleStyle)
                    }
                },
                update = { view ->
                    applySubtitleStyle(view, subtitleScale, subtitlePosition, subtitleStyle)
                    playerView = view
                    view.player = player
                },
                modifier = Modifier.fillMaxSize(),
            )
        } else {
            CoverImage(
                url = item.cover,
                contentDescription = item.title,
                modifier = Modifier.fillMaxSize(),
                contentScale = ContentScale.Crop,
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(0x9907080C)),
            )
        }

        // 点击视频区域显隐控制条
        Box(
            modifier = Modifier
                .fillMaxSize()
                .clickableNoRipple { controlsVisible = !controlsVisible },
        )

        if (episode != null) {
            Text(
                text = "${source.name} · ${episode.name}",
                style = MaterialTheme.typography.labelSmall,
                color = Color.White.copy(alpha = 0.9f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .fillMaxWidth()
                    .background(
                        Brush.verticalGradient(
                            0f to Color(0xB3000000),
                            1f to Color.Transparent,
                        )
                    )
                    .padding(horizontal = 12.dp, vertical = 8.dp),
            )
        }

        // 常驻全屏入口：控制条会随播放自动隐藏，遥控器也要随时能进全屏
        Row(
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(top = 6.dp, end = 8.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(Color.Black.copy(alpha = 0.55f))
                .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                .clickableNoRipple {
                    player?.pause()
                    onFullscreen(episodeIndex, positionMs)
                }
                .padding(horizontal = 10.dp, vertical = 5.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                imageVector = Icons.Default.Fullscreen,
                contentDescription = "全屏播放",
                tint = Color.White,
                modifier = Modifier.size(16.dp),
            )
            Spacer(Modifier.width(4.dp))
            Text(
                text = "全屏",
                style = MaterialTheme.typography.labelSmall,
                color = Color.White,
            )
        }

        when {
            resolving -> CircularProgressIndicator(
                color = colors.brand,
                modifier = Modifier.align(Alignment.Center).size(34.dp),
            )

            error != null -> Column(
                modifier = Modifier.align(Alignment.Center).padding(horizontal = 24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = error.orEmpty(),
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.danger,
                )
                Spacer(Modifier.height(8.dp))
                Text(
                    text = "点击重试",
                    style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
                    color = colors.brandSecondary,
                    modifier = Modifier
                        .clip(RoundedCornerShape(6.dp))
                        .focusRing(RoundedCornerShape(6.dp), scaleOnFocus = false)
                        .clickable { retrySignal++ }
                        .padding(horizontal = 10.dp, vertical = 5.dp),
                )
            }

            player == null || !playing -> RoundIconButton(
                icon = Icons.Default.PlayArrow,
                contentDescription = "播放",
                onClick = {
                    val p = player
                    if (p != null) p.play() else startSignal++
                    controlsVisible = true
                },
                tint = Color.White,
                containerColor = Color(0x99000000),
                bordered = true,
                size = 58.dp,
                modifier = Modifier.align(Alignment.Center),
            )
        }

        if (controlsVisible || !playing) {
            Row(
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .background(
                        Brush.verticalGradient(
                            0f to Color.Transparent,
                            1f to Color(0xD9000000),
                        )
                    )
                    .padding(start = 6.dp, end = 6.dp, top = 18.dp, bottom = 2.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(
                    modifier = Modifier
                        .size(34.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                        .clickableNoRipple {
                            val p = player
                            if (p == null) startSignal++ else if (p.isPlaying) p.pause() else p.play()
                            controlsVisible = true
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = if (playing) Icons.Default.Pause else Icons.Default.PlayArrow,
                        contentDescription = if (playing) "暂停" else "播放",
                        tint = Color.White,
                        modifier = Modifier.size(20.dp),
                    )
                }
                Text(
                    text = formatPosition(positionMs),
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                    ),
                    color = Color.White,
                )
                Slider(
                    value = if (durationMs > 0) {
                        (positionMs.toFloat() / durationMs).coerceIn(0f, 1f)
                    } else {
                        0f
                    },
                    onValueChange = { value ->
                        if (durationMs > 0) positionMs = (value * durationMs).toLong()
                    },
                    onValueChangeFinished = {
                        if (durationMs > 0) player?.seekTo(positionMs)
                    },
                    modifier = Modifier.weight(1f).padding(horizontal = 6.dp),
                )
                Text(
                    text = formatPosition(durationMs),
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                    ),
                    color = Color.White.copy(alpha = 0.75f),
                )
                Box(
                    modifier = Modifier
                        .size(34.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                        .clickableNoRipple {
                            player?.pause()
                            onFullscreen(episodeIndex, positionMs)
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = Icons.Default.Fullscreen,
                        contentDescription = "全屏播放",
                        tint = Color.White,
                        modifier = Modifier.size(20.dp),
                    )
                }
            }
        }
    }
}

/** 内嵌播放器复用全屏播放器的请求头 / HLS 判定逻辑。 */
private fun buildDetailPlayer(req: PlayRequest): ExoPlayer {
    val headers = LinkedHashMap(req.headers)
    if (headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
        headers["User-Agent"] = req.userAgent
            ?: "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 Chrome/124.0"
    }
    req.referer?.let { ref ->
        if (headers.keys.none { it.equals("Referer", ignoreCase = true) }) headers["Referer"] = ref
    }
    val httpFactory = DefaultHttpDataSource.Factory()
        .setDefaultRequestProperties(headers)
        .setAllowCrossProtocolRedirects(true)
        .setConnectTimeoutMs(15_000)
        .setReadTimeoutMs(20_000)
    val player = ExoPlayer.Builder(com.catclaw.video.CatClawApp.context())
        .setMediaSourceFactory(DefaultMediaSourceFactory(httpFactory))
        .setAudioAttributes(
            AudioAttributes.Builder()
                .setUsage(C.USAGE_MEDIA)
                .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                .build(),
            true,
        )
        .build()
    val lower = req.url.lowercase()
    val mediaSource = if (lower.contains("m3u8") || lower.contains("application/vnd.apple.mpegurl")) {
        HlsMediaSource.Factory(httpFactory).createMediaSource(MediaItem.fromUri(req.url))
    } else {
        ProgressiveMediaSource.Factory(httpFactory).createMediaSource(MediaItem.fromUri(req.url))
    }
    player.setMediaSource(mediaSource)
    player.prepare()
    return player
}

@Composable
private fun EpisodeCell(text: String, highlighted: Boolean, onClick: () -> Unit) {
    val colors = CatClaw.colors
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .height(32.dp)
            .clip(RoundedCornerShape(7.dp))
            .then(
                if (highlighted) {
                    Modifier.background(
                        Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)),
                        RoundedCornerShape(7.dp),
                    )
                } else {
                    Modifier.background(colors.surface)
                        .border(1.dp, colors.hairline, RoundedCornerShape(7.dp))
                }
            )
            .focusRing(RoundedCornerShape(7.dp), scaleOnFocus = false)
            .clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
            color = if (highlighted) colors.onBrand else colors.textSecondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 4.dp),
        )
    }
}

@Composable
private fun DetailSkeleton(wide: Boolean) {
    Column(modifier = Modifier.padding(Space.screenH)) {
        Row {
            PosterThumb(cover = null, width = if (wide) 148.dp else 104.dp)
            Spacer(Modifier.width(Space.md))
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Space.sm)) {
                Box(Modifier.fillMaxWidth(0.7f).height(18.dp).clip(RoundedCornerShape(Radius.xs)).background(CatClaw.colors.skeleton))
                Box(Modifier.fillMaxWidth(0.4f).height(12.dp).clip(RoundedCornerShape(Radius.xs)).background(CatClaw.colors.skeleton))
                Box(Modifier.fillMaxWidth(0.55f).height(12.dp).clip(RoundedCornerShape(Radius.xs)).background(CatClaw.colors.skeleton))
                Spacer(Modifier.height(Space.sm))
                Box(Modifier.width(140.dp).height(36.dp).clip(CatClawShape.button).background(CatClaw.colors.skeleton))
            }
        }
        Spacer(Modifier.height(Space.xl))
        Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
            repeat(4) {
                Box(
                    modifier = Modifier
                        .width(72.dp)
                        .height(40.dp)
                        .clip(RoundedCornerShape(Radius.sm))
                        .background(CatClaw.colors.skeleton),
                )
            }
        }
        Spacer(Modifier.height(Space.lg))
        repeat(3) {
            Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                repeat(4) {
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .height(44.dp)
                            .clip(RoundedCornerShape(Radius.sm))
                            .background(CatClaw.colors.skeleton),
                    )
                }
            }
            Spacer(Modifier.height(Space.sm))
        }
    }
}

private fun formatPosition(ms: Long): String {
    val total = (ms / 1000).coerceAtLeast(0)
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%02d:%02d".format(m, s)
}
