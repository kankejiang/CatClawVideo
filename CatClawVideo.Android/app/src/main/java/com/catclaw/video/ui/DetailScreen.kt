@file:OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)

package com.catclaw.video.ui

import android.content.res.Configuration
import android.view.LayoutInflater
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.ChevronLeft
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.Fullscreen
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.movableContentOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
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
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.ui.PlayerView
import com.catclaw.video.R
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.CastMember
import com.catclaw.video.data.player.PlaybackRules
import com.catclaw.video.data.douban.DoubanApi
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.provider.CrossSourceRules
import com.catclaw.video.data.provider.PlayUrlSniffer
import com.catclaw.video.data.provider.WebPlaybackResolver
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.DotSliderThumb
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
import kotlin.math.roundToInt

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
    CrossSourceDetailHost(
        container = container,
        originalItem = item,
        onBack = onBack,
        onPlay = onPlay,
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun DetailContentScreen(
    container: AppContainer,
    item: VodItem,
    onBack: () -> Unit,
    onPlay: (VodItem, VodPlaySource, VodEpisode, Int, Long) -> Unit,
    favoriteItem: VodItem = item,
    onRecover: (() -> Unit)? = null,
    onDetailFailed: ((VodItem, String) -> Unit)? = null,
) {
    val colors = CatClaw.colors
    val context = androidx.compose.ui.platform.LocalContext.current
    val scope = rememberCoroutineScope()
    val widthClass = rememberWidthClass()
    val wide = widthClass != com.catclaw.video.ui.theme.WidthClass.Compact
    val columns = widthClass.episodeColumns
    /** 横屏走「左播放器 + 右信息/选集」分区布局，竖屏保持单列。 */
    val landscape =
        LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE

    var sources by remember { mutableStateOf<List<VodPlaySource>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    /** 全屏返回时先恢复当时的线路/集，避免详情页从默认第 0 集重新开始。 */
    val pendingReturn = remember(item.sourceKey, item.id) { container.peekPlayerReturn(item) }
    var selectedSourceIndex by remember { mutableIntStateOf(pendingReturn?.sourceIndex ?: 0) }
    var favorite by remember { mutableStateOf(false) }
    var resume by remember { mutableStateOf<VideoDatabase.HistoryRow?>(null) }
    var resumeEpisodeIndex by remember { mutableIntStateOf(-1) }
    /** 剧情简介：详情接口的 `vod_content`，清洗成纯文本后展示。 */
    var intro by remember { mutableStateOf<String?>(null) }
    var cast by remember { mutableStateOf<List<com.catclaw.video.data.model.CastMember>>(emptyList()) }
    var director by remember { mutableStateOf<String?>(null) }
    var writers by remember { mutableStateOf<String?>(null) }
    var actorInfo by remember { mutableStateOf<com.catclaw.video.data.model.CastMember?>(null) }
    /** 详情页内嵌播放器当前选中的集。 */
    var selectedEpisodeIndex by remember { mutableIntStateOf(pendingReturn?.episodeIndex ?: 0) }
    /** 每次点播放/换集自增，驱动内嵌播放器起播。 */
    var playSignal by remember { mutableIntStateOf(0) }
    /** 自动连播切集计数：让内嵌播放器知道这次起播是自动的（不要弹出控制条）。 */
    var autoNextSignal by remember { mutableIntStateOf(0) }
    /** 选集分页：默认每页 20 集，避免几十上百集直接铺在详情页底部。 */
    var episodePage by remember(item.sourceKey, item.id) { mutableIntStateOf(0) }

    val currentSource = sources.getOrNull(selectedSourceIndex)
    val episodes = currentSource?.episodes.orEmpty()
    val episodesPerPage = 20
    val episodePageCount = if (episodes.isEmpty()) 1 else (episodes.size + episodesPerPage - 1) / episodesPerPage
    LaunchedEffect(selectedSourceIndex, episodes.size, selectedEpisodeIndex) {
        val target = (selectedEpisodeIndex / episodesPerPage).coerceIn(0, episodePageCount - 1)
        if (target != episodePage) episodePage = target
    }
    val safeEpisodePage = episodePage.coerceIn(0, episodePageCount - 1)
    val episodePageStart = safeEpisodePage * episodesPerPage
    val visibleEpisodes = episodes.drop(episodePageStart).take(episodesPerPage)

    // 详情页若被导航保留在组合中，回前台时也要把选中项对齐到全屏里切到的线路/集。
    // 新组合（常规返回路径）则由 load() 读取同一份交接来恢复。
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        val returned = container.peekPlayerReturn(item) ?: return@LifecycleEventEffect
        if (!Prefs.showPreview(context)) return@LifecycleEventEffect
        val loaded = sources
        if (loaded.getOrNull(returned.sourceIndex)?.episodes?.getOrNull(returned.episodeIndex) == null) {
            return@LifecycleEventEffect
        }
        if (selectedSourceIndex != returned.sourceIndex) selectedSourceIndex = returned.sourceIndex
        if (selectedEpisodeIndex != returned.episodeIndex) selectedEpisodeIndex = returned.episodeIndex
    }

    /**
     * 选集/播放：开预览时起内嵌播放器，关预览（TVBox SHOW_PREVIEW=false）时直接进全屏。
     *
     * @param autoNext true = 上一集播完自动切过来的，新视频起播时保持控制条隐藏
     */
    fun playSelected(index: Int, startPositionMs: Long = 0L, autoNext: Boolean = false) {
        if (autoNext) autoNextSignal++
        selectedEpisodeIndex = index.coerceAtLeast(0)
        // 选集后立刻把「当前集 + 当前进度」写进历史，不等播放器 3 秒回调；
        // 详情页内嵌播放器原来完全没有历史写入，切集后重进会回到旧集。
        val historySource = currentSource
        val historyEpisode = historySource?.episodes?.getOrNull(selectedEpisodeIndex)
        if (historySource != null && historyEpisode != null &&
            item.sourceKey != "push" && item.sourceKey != "local"
        ) {
            scope.launch(Dispatchers.IO) {
                runCatching {
                    container.db.upsertHistory(
                        item,
                        historySource.name,
                        historyEpisode.name,
                        startPositionMs.coerceAtLeast(0L),
                        0L,
                        keepMax = Prefs.historyLimit(context),
                        mergeSameName = Prefs.historyMerge(context),
                    )
                }
            }
        }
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
            container.discardPlayerReturn(item)
            message = "找不到该条目所属的站点，可能是订阅已更换"
            loading = false
            onDetailFailed?.invoke(item, message.orEmpty())
            return
        }
        val key = "${item.sourceKey}#${item.id}"
        val cached = container.cachedDetail(key)
        val detail = cached
            ?: runCatching { container.repo.getDetail(site, item) }
                .getOrElse {
                    message = "拉取详情失败：${it.message ?: it.javaClass.simpleName}"
                    com.catclaw.video.data.model.VodDetail()
                }
        if (cached == null && detail.sources.isNotEmpty()) {
            container.cacheDetail(key, detail)
        }
        val loaded = detail.sources
        sources = loaded
        var returned = container.peekPlayerReturn(item)
        if (returned != null && !Prefs.showPreview(context)) {
            container.discardPlayerReturn(item)
            returned = null
        }
        // 简介优先用详情接口的；列表/历史里带过就直接兜底
        intro = detail.content ?: item.content
        // 源的 vod_actor 只有姓名；先兜底显示，随后外部 celebrities 接口补头像与角色
        cast = detail.cast.ifEmpty {
            detail.actors.map { com.catclaw.video.data.model.CastMember(it) }
        }
        director = detail.director
        writers = detail.writers
        val history = container.resumeFor(item)
        resume = history
        resumeEpisodeIndex = -1
        val lastEpisodeName = history?.episodeName
        if (!lastEpisodeName.isNullOrBlank()) {
            val sourceIdx = history.routeName?.let { wanted ->
                loaded.indexOfFirst { src ->
                    CrossSourceRules.normalizedTitle(src.name) ==
                        CrossSourceRules.normalizedTitle(wanted) &&
                        src.episodes.any { CrossSourceRules.episodeMatch(
                            CrossSourceRules.normalizedTitle(lastEpisodeName),
                            it.name,
                        ) > 0 }
                }.takeIf { it >= 0 }
            } ?: loaded.indexOfFirst { src ->
                src.episodes.any { it.name == lastEpisodeName }
            }
            if (sourceIdx >= 0) {
                selectedSourceIndex = sourceIdx
                resumeEpisodeIndex = loaded[sourceIdx].episodes
                    .indexOfFirst {
                        it.name == lastEpisodeName || CrossSourceRules.episodeMatch(
                            CrossSourceRules.normalizedTitle(lastEpisodeName),
                            it.name,
                        ) > 0
                    }
            }
        }
        val returnedEpisode = returned?.let {
            loaded.getOrNull(it.sourceIndex)?.episodes?.getOrNull(it.episodeIndex)
        }
        if (returned != null && returnedEpisode != null) {
            // 全屏交回的当前集优先于历史记录；只有历史恰好也指向同一集时才保留其续播位置。
            if (selectedSourceIndex != returned.sourceIndex ||
                resumeEpisodeIndex != returned.episodeIndex
            ) {
                resumeEpisodeIndex = -1
            }
            selectedSourceIndex = returned.sourceIndex
            selectedEpisodeIndex = returned.episodeIndex
        } else {
            if (returned != null) container.discardPlayerReturn(item)
            selectedEpisodeIndex = if (resumeEpisodeIndex >= 0) resumeEpisodeIndex else 0
        }
        if (loaded.isEmpty() && message == null) message = "该站点没有返回可播放线路"
        loading = false
        // 打开详情即视为已查看更新：清掉该片的待更新红点，并把已知集数推进到当前最新。
        val latestLine = loaded.maxByOrNull { it.episodes.size }
        val maxEpisodes = latestLine?.episodes?.size ?: 0
        if (maxEpisodes > 0) {
            val latestEpisodeName = latestLine?.episodes?.lastOrNull()?.name
            container.videoUpdates.recordDetailSeen(item, maxEpisodes, latestEpisodeName)
            if (favoriteItem.sourceKey != item.sourceKey || favoriteItem.id != item.id) {
                container.videoUpdates.recordDetailSeen(favoriteItem, maxEpisodes, latestEpisodeName)
            }
        }
        // 订阅源多半没有演职员：详情缺头像/角色时异步调豆瓣 celebrities 补齐，失败静默忽略。
        if (cast.none { it.avatarUrl != null } || director.isNullOrBlank()) {
            val title = item.title
            val year = item.year
            scope.launch {
                val credits = DoubanApi.credits(title, year)
                if (credits != null) {
                    if (credits.actors.isNotEmpty()) cast = credits.actors
                    if (director.isNullOrBlank()) director = credits.director
                    if (writers.isNullOrBlank()) writers = credits.writers
                }
                if ((cast.none { it.avatarUrl != null } || director.isNullOrBlank()) &&
                    com.catclaw.video.data.prefs.Prefs.tmdbApiKey(context).isNotEmpty()
                ) {
                    val tmdb = com.catclaw.video.data.douban.TmdbApi.credits(title, year)
                    if (tmdb != null) {
                        if (cast.none { it.avatarUrl != null } && tmdb.actors.isNotEmpty()) cast = tmdb.actors
                        if (director.isNullOrBlank()) director = tmdb.director
                    }
                }
            }
        }
        message?.let { onDetailFailed?.invoke(item, it) }
    }

    LaunchedEffect(item.sourceKey, item.id) {
        favorite = withContext(Dispatchers.IO) {
            runCatching { container.db.isFavorite(favoriteItem.sourceKey, favoriteItem.id) }.getOrDefault(false)
        }
        load()
    }

    fun toggleFavorite() {
        scope.launch {
            withContext(Dispatchers.IO) {
                if (favorite) {
                    container.db.removeFavorite(favoriteItem.sourceKey, favoriteItem.id)
                } else {
                    container.db.addFavorite(favoriteItem)
                }
            }
            favorite = !favorite
            if (favorite) {
                val latestLine = sources.maxByOrNull { it.episodes.size }
                val maxEpisodes = latestLine?.episodes?.size ?: 0
                if (maxEpisodes > 0) {
                    container.videoUpdates.recordDetailSeen(
                        favoriteItem,
                        maxEpisodes,
                        latestLine?.episodes?.lastOrNull()?.name,
                    )
                }
            } else {
                container.videoUpdates.pruneToLibrary()
            }
        }
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = item.title,
                subtitle = item.siteName ?: "DETAIL",
                onBack = onBack,
                actions = {
                    // 横屏看片时右上角直接切线路，不用先滚到选集区找线路下拉。
                    if (landscape && sources.size > 1) {
                        SourceDropdown(
                            sources = sources,
                            selectedIndex = selectedSourceIndex,
                            onSelect = {
                                selectedSourceIndex = it
                                selectedEpisodeIndex = 0
                                episodePage = 0
                            },
                        )
                        Spacer(Modifier.width(Space.sm))
                    }
                    if (onRecover != null) {
                        CatClawChip(
                            text = "跨源搜索",
                            selected = false,
                            onClick = onRecover,
                        )
                    }
                },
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
                primaryText = if (onRecover != null) "跨源搜索此片" else "重试",
                onRetry = {
                    if (onRecover != null) onRecover() else scope.launch { load() }
                },
                secondaryText = if (onRecover != null) "重试" else "返回",
                onSecondary = {
                    if (onRecover != null) scope.launch { load() } else onBack()
                },
                tertiaryText = if (onRecover != null) "返回" else null,
                onTertiary = if (onRecover != null) onBack else null,
            )

            currentSource == null || episodes.isEmpty() -> EmptyState(
                icon = Icons.Outlined.Info,
                title = "没有可播放线路",
                description = if (onRecover != null) "该站点返回了空剧集，可跨源搜索同名影片" else "该站点返回了空剧集，换一个片源或稍后重试",
                actionText = if (onRecover != null) "跨源搜索此片" else "重试",
                onAction = {
                    if (onRecover != null) onRecover() else scope.launch { load() }
                },
            )

            else -> {
                val source = currentSource
                val resumeLine = resume?.let {
                    "上次看到 ${it.episodeName.orEmpty()} · ${formatPosition(it.positionMs)}"
                }
                val startPos = if (selectedEpisodeIndex == resumeEpisodeIndex) {
                    resume?.positionMs ?: 0L
                } else {
                    0L
                }
                val onFullscreen: (Int, Long) -> Unit = { index, positionMs ->
                    episodes.getOrNull(index)?.let { ep ->
                        onPlay(item, source, ep, index, positionMs)
                    }
                }
                // 旋转只会切换详情页横/竖布局；播放器内容用 movableContent 跨分支移动，
                // 避免 DetailPlayer 被销毁后重建 ExoPlayer、重新解析和重新缓冲。
                var playerActive by remember { mutableStateOf(false) }
                var slotHeight by remember { mutableStateOf<Dp?>(null) }
                val playerSlot = remember(
                    item.sourceKey,
                    item.id,
                    source,
                    selectedSourceIndex,
                    selectedEpisodeIndex,
                    playSignal,
                    startPos,
                    autoNextSignal,
                ) {
                    movableContentOf<Modifier, Boolean, Boolean, () -> Unit> { modifier, mini, wide, onMiniTap ->
                        DetailPlayer(
                            container = container,
                            item = item,
                            source = source,
                            sourceIndex = selectedSourceIndex,
                            episodeIndex = selectedEpisodeIndex.coerceIn(0, (episodes.size - 1).coerceAtLeast(0)),
                            playSignal = playSignal,
                            startPositionMs = startPos,
                            wide = wide,
                            autoNextSignal = autoNextSignal,
                            onFullscreen = onFullscreen,
                            onRecover = onRecover,
                            onEnded = {
                                if (selectedEpisodeIndex + 1 < episodes.size) {
                                    playSelected(selectedEpisodeIndex + 1, autoNext = true)
                                }
                            },
                            modifier = modifier,
                            mini = mini,
                            onMiniTap = onMiniTap,
                            onActiveChanged = { playerActive = it },
                            onFrameHeightChanged = { slotHeight = it },
                        )
                    }
                }
                if (landscape) {
                    DetailLandscape(
                        container = container,
                        item = item,
                        source = source,
                        sources = sources,
                        episodes = episodes,
                        selectedSourceIndex = selectedSourceIndex,
                        selectedEpisodeIndex = selectedEpisodeIndex,
                        playSignal = playSignal,
                        startPositionMs = startPos,
                        resumeText = resumeLine,
                        intro = intro,
                        cast = cast,
                        director = director,
                        writers = writers,
                        favorite = favorite,
                        showPreview = Prefs.showPreview(context),
                        onToggleFavorite = { toggleFavorite() },
                        onActorClick = { actorInfo = it },
                        episodePage = safeEpisodePage,
                        episodePageCount = episodePageCount,
                        episodePageStart = episodePageStart,
                        visibleEpisodes = visibleEpisodes,
                        onEpisodePageChange = { episodePage = it },
                        onSelectSource = {
                            selectedSourceIndex = it
                            selectedEpisodeIndex = 0
                        },
                        onPlayEpisode = { playSelected(it) },
                        autoNextSignal = autoNextSignal,
                        onAutoNextEpisode = { playSelected(it, autoNext = true) },
                        onFullscreen = onFullscreen,
                        onRecover = onRecover,
                        playerSlot = playerSlot,
                    )
                } else {
                    // 竖屏：播放窗口改为浮在列表之上的常驻层（不再是 LazyGrid 的普通项）。
                    // 以前它跟着列表项一起滚出屏幕 → 被 Lazy 回收 → 播放器 release，选个集就断播；
                    // 现在向上滑动浏览选集时窗口缩到右上角小窗继续播，列表里只留一个等高占位项。
                    val showPreview = Prefs.showPreview(context)
                    val gridState = rememberLazyGridState()
                    val density = LocalDensity.current
                    val config = LocalConfiguration.current
                    val screenW = config.screenWidthDp.dp
                    val slotHeightDp = slotHeight ?: if (wide) 340.dp else screenW * 9f / 16f
                    val slotHeightPx = with(density) { slotHeightDp.roundToPx() }
                    val scrolledPastPlayer by remember(slotHeightPx) {
                        derivedStateOf {
                            DetailMiniPlayerRules.isScrolledPastPlayer(
                                firstVisibleItemIndex = gridState.firstVisibleItemIndex,
                                firstVisibleItemScrollOffset = gridState.firstVisibleItemScrollOffset,
                                playerHeightPx = slotHeightPx,
                            )
                        }
                    }
                    val mini = showPreview && scrolledPastPlayer && playerActive
                    Box(
                        modifier = Modifier.fillMaxSize().clipToBounds(),
                        contentAlignment = Alignment.TopCenter,
                    ) {
                        LazyVerticalGrid(
                            state = gridState,
                            columns = GridCells.Fixed(columns),
                            modifier = Modifier.widthIn(max = 1200.dp).fillMaxWidth(),
                            contentPadding = PaddingValues(bottom = Space.xxl),
                            horizontalArrangement = Arrangement.spacedBy(Space.sm),
                            verticalArrangement = Arrangement.spacedBy(Space.sm),
                        ) {
                            // TVBox SHOW_PREVIEW：关闭后详情页不再加载/显示内嵌播放器
                            if (showPreview) {
                                item(span = { GridItemSpan(maxLineSpan) }, key = "player") {
                                    // 只占住原来的窗口位置；真正的播放窗口是下面那个常驻浮层
                                    Box(modifier = Modifier.fillMaxWidth().height(slotHeightDp))
                                }
                            }

                            item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
                                DetailHero(
                                    item = item,
                                    wide = wide,
                                    intro = intro,
                                    resumeText = resumeLine,
                                    favorite = favorite,
                                    onToggleFavorite = { toggleFavorite() },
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
                                    EpisodesHeader(
                                        episodesCount = episodes.size,
                                        sources = sources,
                                        selectedSourceIndex = selectedSourceIndex,
                                        onSelectSource = {
                                            selectedSourceIndex = it
                                            selectedEpisodeIndex = 0
                                        },
                                    )
                                    EpisodePager(
                                        page = safeEpisodePage,
                                        pageCount = episodePageCount,
                                        pageStart = episodePageStart,
                                        pageEnd = episodePageStart + visibleEpisodes.size,
                                        onPageChange = { episodePage = it },
                                    )
                                    Spacer(Modifier.height(6.dp))
                                }
                            }

                            itemsIndexed(visibleEpisodes, key = { index, ep -> "$selectedSourceIndex#${episodePageStart + index}#${ep.name}" }) { localIndex, ep ->
                                val index = episodePageStart + localIndex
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

                            if (cast.isNotEmpty() || !director.isNullOrBlank() || !writers.isNullOrBlank()) {
                                item(span = { GridItemSpan(maxLineSpan) }, key = "cast") {
                                    Column(
                                        modifier = Modifier.padding(
                                            start = Space.screenH,
                                            end = Space.screenH,
                                            top = Space.md,
                                            bottom = Space.md,
                                        ),
                                    ) {
                                        CastSection(
                                            cast = cast,
                                            director = director,
                                            writers = writers,
                                            onActorClick = { actorInfo = it },
                                        )
                                    }
                                }
                            }
                        }

                        if (showPreview) {
                            val miniWidth = DetailMiniPlayerRules.miniWidthDp(screenW.value).dp
                            val miniHeight = DetailMiniPlayerRules.miniHeightDp(screenW.value).dp
                            val playerModifier = if (mini) {
                                // 悬浮小窗：右上角 16:9 小窗（拖动/点击手势在 DetailPlayer 内部处理）
                                Modifier
                                    .align(Alignment.TopEnd)
                                    .padding(top = Space.md, end = Space.md)
                                    .size(miniWidth, miniHeight)
                            } else {
                                // 大窗：跟着列表一起滚（占位项滚多少，窗口上移多少），
                                // 滚动由 offset lambda 在布局阶段读取，不触发重组。
                                Modifier
                                    .align(Alignment.TopCenter)
                                    .offset {
                                        val y = if (gridState.firstVisibleItemIndex == 0) {
                                            -gridState.firstVisibleItemScrollOffset
                                        } else {
                                            -slotHeightPx
                                        }
                                        IntOffset(0, y)
                                    }
                                    .widthIn(max = 1200.dp)
                                    .fillMaxWidth()
                            }
                            playerSlot(playerModifier, mini, wide) {
                                scope.launch { gridState.animateScrollToItem(0) }
                            }
                        }
                    }
                }
            }
        }
        actorInfo?.let { member ->
            ActorInfoDialog(member = member, onDismiss = { actorInfo = null })
        }
    }
}

/**
 * 选集头：标题 + 集数 + 线路下拉框（竖屏/横屏共用）。
 */
@Composable
private fun EpisodesHeader(
    episodesCount: Int,
    sources: List<VodPlaySource>,
    selectedSourceIndex: Int,
    onSelectSource: (Int) -> Unit,
) {
    val colors = CatClaw.colors
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(
            text = "选集",
            style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
            color = colors.textPrimary,
        )
        Spacer(Modifier.width(6.dp))
        Text(
            text = "共 $episodesCount 集",
            style = MaterialTheme.typography.labelSmall,
            color = colors.textTertiary,
        )
        Spacer(Modifier.weight(1f))
        // 线路选择：原来的一排芯片在 4 条以上会横向溢出，改成下拉框
        SourceDropdown(
            sources = sources,
            selectedIndex = selectedSourceIndex,
            onSelect = onSelectSource,
        )
    }
}

/** 选集分页：只显示当前页，避免几十上百集一次性铺满详情页。 */
@Composable
private fun EpisodePager(
    page: Int,
    pageCount: Int,
    pageStart: Int,
    pageEnd: Int,
    onPageChange: (Int) -> Unit,
) {
    if (pageCount <= 1) return
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = "第 ${page + 1} / $pageCount 页 · ${pageStart + 1}-$pageEnd 集",
            style = MaterialTheme.typography.labelSmall,
            color = colors.textTertiary,
        )
        Spacer(Modifier.weight(1f))
        EpisodePageArrow(
            icon = Icons.Default.ChevronLeft,
            contentDescription = "上一页选集",
            enabled = page > 0,
            onClick = { onPageChange(page - 1) },
        )
        Spacer(Modifier.width(4.dp))
        EpisodePageArrow(
            icon = Icons.Default.ChevronRight,
            contentDescription = "下一页选集",
            enabled = page < pageCount - 1,
            onClick = { onPageChange(page + 1) },
        )
    }
}

@Composable
private fun EpisodePageArrow(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    contentDescription: String,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    Box(
        modifier = Modifier
            .size(30.dp)
            .clip(CircleShape)
            .background(if (enabled) colors.surface else colors.surfaceSunken)
            .then(
                if (enabled) {
                    Modifier
                        .focusRing(CircleShape, scaleOnFocus = false)
                        .clickableNoRipple(onClick)
                } else {
                    Modifier
                }
            ),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = icon,
            contentDescription = contentDescription,
            tint = if (enabled) colors.textPrimary else colors.textTertiary,
            modifier = Modifier.size(18.dp),
        )
    }
}

/**
 * 横屏详情页：左侧 16:9 播放器 + 右侧信息/线路/选集。
 *
 * <p>竖屏是「通栏播放器 + 信息 + 选集」的单列垂直流；直接把 340dp 高的播放器
 * 拉到整屏宽会把标题和选集全部推出首屏（实测横屏打开只看得见一个播放器）。
 * 横屏改成左右分区：左边看画面、右边选集，选集用自适应列宽铺满右栏，
 * 不再出现 3 集只占 3/8 宽、右边留一大片空的情况。</p>
 */
@Composable
private fun DetailLandscape(
    container: AppContainer,
    item: VodItem,
    source: VodPlaySource,
    sources: List<VodPlaySource>,
    episodes: List<VodEpisode>,
    selectedSourceIndex: Int,
    selectedEpisodeIndex: Int,
    playSignal: Int,
    startPositionMs: Long,
    resumeText: String?,
    intro: String?,
    cast: List<com.catclaw.video.data.model.CastMember>,
    director: String?,
    writers: String?,
    favorite: Boolean,
    showPreview: Boolean,
    onToggleFavorite: () -> Unit,
    onActorClick: (com.catclaw.video.data.model.CastMember) -> Unit,
    episodePage: Int,
    episodePageCount: Int,
    episodePageStart: Int,
    visibleEpisodes: List<VodEpisode>,
    onEpisodePageChange: (Int) -> Unit,
    onSelectSource: (Int) -> Unit,
    onPlayEpisode: (Int) -> Unit,
    autoNextSignal: Int,
    onAutoNextEpisode: (Int) -> Unit,
    onFullscreen: (Int, Long) -> Unit,
    onRecover: (() -> Unit)?,
    playerSlot: @Composable (Modifier, Boolean, Boolean, () -> Unit) -> Unit,
) {
    val episodeFocusRequesters = remember(visibleEpisodes.size) {
        List(visibleEpisodes.size.coerceAtLeast(1)) { FocusRequester() }
    }
    val firstEpisodeFocus = episodeFocusRequesters.first()
    val firstActorFocus = remember { FocusRequester() }
    val episodeGridState = rememberLazyGridState()
    val episodeScope = rememberCoroutineScope()
    var focusedEpisodeIndex by remember { mutableIntStateOf(-1) }

    fun episodeColumns(): Int {
        val info = episodeGridState.layoutInfo.visibleItemsInfo
        if (info.isEmpty()) return 1
        return info.groupBy { it.offset.y }.values.maxOf { it.size }.coerceAtLeast(1)
    }

    fun moveEpisodeRow(delta: Int): Boolean {
        val current = focusedEpisodeIndex
        if (current !in visibleEpisodes.indices) return false
        val target = current + delta * episodeColumns()
        if (target !in visibleEpisodes.indices) return false
        episodeScope.launch {
            episodeGridState.animateScrollToItem(target)
            delay(80)
            runCatching { episodeFocusRequesters[target].requestFocus() }
        }
        return true
    }

    Row(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = Space.screenH, vertical = Space.xs),
        horizontalArrangement = Arrangement.spacedBy(Space.md),
    ) {
        // 左：播放器靠上，和右侧选集/信息顶端齐平；演职员名单放在播放窗下面。
        Column(
            modifier = Modifier
                // 左右等宽：原来 1.15 让播放器偏大，16:9 之后演职员区常被压到
                // 不足一行头像的高度。稍微收一点播放器，演职员完整显示。
                .weight(1f)
                .fillMaxHeight(),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(Radius.md))
                    .background(Color.Black),
            ) {
                if (showPreview) {
                    playerSlot(Modifier.fillMaxWidth().aspectRatio(16f / 9f), false, false) {}
                } else {
                    Box(modifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f)) {
                        CoverImage(
                            url = item.cover,
                            contentDescription = item.title,
                            modifier = Modifier.fillMaxSize(),
                            contentScale = ContentScale.Crop,
                        )
                    }
                }
            }
            if (cast.isNotEmpty() || !director.isNullOrBlank() || !writers.isNullOrBlank()) {
                Spacer(Modifier.height(Space.md))
                // 横屏高度有限：播放器 16:9 之后留给演职员的空间可能不足 42dp，
                // 直接摆在 Column 里会把头像测量成扁条。这里只让演职员区自己滚动，
                // 播放器保持固定位置。
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .verticalScroll(rememberScrollState()),
                ) {
                    CastSection(
                        cast = cast,
                        director = director,
                        writers = writers,
                        onActorClick = onActorClick,
                        firstActorFocus = firstActorFocus,
                        episodeFocus = firstEpisodeFocus,
                    )
                }
            }
        }

        // 右：信息 + 线路 + 选集（整栏可滚动，选集自适应列宽）
        LazyVerticalGrid(
            state = episodeGridState,
            columns = GridCells.Adaptive(minSize = 84.dp),
            modifier = Modifier
                .weight(1f)
                .fillMaxHeight(),
            contentPadding = PaddingValues(bottom = Space.lg),
            horizontalArrangement = Arrangement.spacedBy(Space.sm),
            verticalArrangement = Arrangement.spacedBy(Space.sm),
        ) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
                DetailHero(
                    item = item,
                    wide = false,
                    intro = intro,
                    resumeText = resumeText,
                    favorite = favorite,
                    onToggleFavorite = onToggleFavorite,
                    padH = 0.dp,
                )
            }

            item(span = { GridItemSpan(maxLineSpan) }, key = "episodes-title") {
                Column(modifier = Modifier.padding(top = Space.xs)) {
                    EpisodesHeader(
                        episodesCount = episodes.size,
                        sources = sources,
                        selectedSourceIndex = selectedSourceIndex,
                        onSelectSource = onSelectSource,
                    )
                    EpisodePager(
                        page = episodePage,
                        pageCount = episodePageCount,
                        pageStart = episodePageStart,
                        pageEnd = episodePageStart + visibleEpisodes.size,
                        onPageChange = onEpisodePageChange,
                    )
                    Spacer(Modifier.height(6.dp))
                }
            }

            itemsIndexed(visibleEpisodes, key = { index, ep -> "$selectedSourceIndex#${episodePageStart + index}#${ep.name}" }) { localIndex, ep ->
                val index = episodePageStart + localIndex
                EpisodeCell(
                    text = episodeLabel(ep.name, index),
                    highlighted = index == selectedEpisodeIndex,
                    onClick = { onPlayEpisode(index) },
                    modifier = Modifier
                        .focusRequester(episodeFocusRequesters[localIndex])
                        .onFocusChanged {
                            if (it.isFocused) focusedEpisodeIndex = localIndex
                        }
                        .onPreviewKeyEvent { event ->
                            if (event.type == KeyEventType.KeyDown) {
                                when (event.key) {
                                    Key.DirectionUp -> moveEpisodeRow(-1)
                                    Key.DirectionDown -> moveEpisodeRow(1)
                                    else -> false
                                }
                            } else {
                                false
                            }
                        }
                        .then(
                            if (index == episodePageStart && cast.isNotEmpty()) {
                                Modifier.focusProperties { left = firstActorFocus }
                            } else {
                                Modifier
                            }
                        ),
                )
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
    intro: String?,
    resumeText: String?,
    favorite: Boolean,
    onToggleFavorite: () -> Unit,
    /** 左右内边距：竖屏整页用 screenH；横屏右栏已经由外层留白，传 0 避免双重缩进。 */
    padH: Dp = Space.screenH,
) {
    val colors = CatClaw.colors
    val posterWidth = if (wide) 96.dp else 76.dp

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = padH, vertical = Space.sm),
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
                Row(verticalAlignment = Alignment.Top) {
                    Text(
                        text = item.title,
                        style = MaterialTheme.typography.titleLarge.copy(fontWeight = FontWeight.ExtraBold),
                        color = colors.textPrimary,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                    Spacer(Modifier.width(6.dp))
                    // 收藏从原来的「播放按钮行」挪到标题右侧：大播放按钮已去掉
                    RoundIconButton(
                        icon = if (favorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                        contentDescription = if (favorite) "取消收藏" else "收藏",
                        onClick = onToggleFavorite,
                        tint = if (favorite) colors.brand else Color.White,
                        containerColor = Color(0x66000000),
                        bordered = true,
                        size = 34.dp,
                    )
                }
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
                // 海报右侧的空白区放剧情简介（详情接口 vod_content）
                if (!intro.isNullOrBlank()) {
                    Spacer(Modifier.height(8.dp))
                    IntroBlock(text = intro, wide = wide)
                }
            }
        }
    }
}

/** 演职员行：外部接口有图时用真实演员照片，缺图时退回姓名首字；点击直接搜人。 */
@Composable
private fun CastSection(
    cast: List<CastMember>,
    director: String?,
    writers: String?,
    onActorClick: (CastMember) -> Unit,
    firstActorFocus: FocusRequester? = null,
    episodeFocus: FocusRequester? = null,
) {
    val colors = CatClaw.colors
    Column(modifier = Modifier.fillMaxWidth()) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "演职员",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 2.sp,
                ),
                color = colors.textTertiary,
            )
        }
        if (!director.isNullOrBlank() || !writers.isNullOrBlank()) {
            Spacer(Modifier.height(5.dp))
            Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                if (!director.isNullOrBlank()) {
                    Text(
                        text = "导演 · $director",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                if (!writers.isNullOrBlank()) {
                    Text(
                        text = "编剧 · $writers",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
        if (cast.isNotEmpty()) {
            Spacer(Modifier.height(8.dp))
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                cast.forEachIndexed { index, member ->
                    val actorModifier = Modifier
                        .then(
                            if (index == 0 && firstActorFocus != null) {
                                Modifier.focusRequester(firstActorFocus)
                            } else {
                                Modifier
                            }
                        )
                        .then(
                            if (episodeFocus != null) {
                                Modifier.focusProperties {
                                    down = episodeFocus
                                    if (index == cast.lastIndex) right = episodeFocus
                                }
                            } else {
                                Modifier
                            }
                        )
                    ActorAvatar(
                        member = member,
                        onClick = { onActorClick(member) },
                        modifier = actorModifier,
                    )
                }
            }
        }
    }
}

@Composable
private fun ActorAvatar(
    member: CastMember,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val name = member.name.trim()
    val bringIntoView = remember { BringIntoViewRequester() }
    val avatarScope = rememberCoroutineScope()
    Column(
        modifier = modifier
            .width(64.dp)
            .clip(RoundedCornerShape(8.dp))
            .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
            .bringIntoViewRequester(bringIntoView)
            .onFocusChanged {
                if (it.isFocused) {
                    avatarScope.launch { bringIntoView.bringIntoView() }
                }
            }
            .clickableNoRipple(onClick)
            .padding(vertical = 2.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        ActorPhoto(member = member, size = 42.dp, contentDescription = "查看 $name 的资料")
        Spacer(Modifier.height(5.dp))
        Text(
            text = name,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textSecondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            textAlign = TextAlign.Center,
        )
        val role = member.character?.trim().orEmpty()
        if (role.isNotEmpty()) {
            Text(
                text = role,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun ActorPhoto(
    member: CastMember,
    size: Dp,
    contentDescription: String?,
) {
    val name = member.name.trim()
    val initial = name.firstOrNull()?.toString().orEmpty().ifEmpty { "?" }
    val palette = listOf(
        Color(0xFFB75A43), Color(0xFF4F7A86), Color(0xFF7B664D),
        Color(0xFF6E5B84), Color(0xFF44705A), Color(0xFF8A5D6C),
    )
    val avatarColor = palette[(name.hashCode() and Int.MAX_VALUE) % palette.size]
    val context = LocalContext.current
    val avatarRequest = remember(member.avatarUrl) {
        member.avatarUrl?.takeIf { it.isNotBlank() }?.let { url ->
            coil.request.ImageRequest.Builder(context)
                .data(url)
                .setHeader("Referer", "https://www.douban.com/")
                .setHeader(
                    "User-Agent",
                    "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 " +
                        "(KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36",
                )
                .crossfade(180)
                .build()
        }
    }
    Box(
        modifier = Modifier
            .size(size)
            .clip(CircleShape)
            .background(avatarColor),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = initial,
            color = Color.White,
            fontSize = (size.value * 0.4f).sp,
            fontWeight = FontWeight.SemiBold,
        )
        if (avatarRequest != null) {
            coil.compose.AsyncImage(
                model = avatarRequest,
                contentDescription = contentDescription,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize(),
            )
        }
    }
}

/** 点击演员不再跳搜索，改为弹窗展示影人资料与代表作品。 */
@Composable
private fun ActorInfoDialog(member: CastMember, onDismiss: () -> Unit) {
    val colors = CatClaw.colors
    var profile by remember(member.doubanId) {
        mutableStateOf<DoubanApi.CelebrityInfo?>(null)
    }
    var loading by remember(member.doubanId) {
        mutableStateOf(!member.doubanId.isNullOrBlank())
    }
    val scrollState = rememberScrollState()
    val closeFocus = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        runCatching { closeFocus.requestFocus() }
    }
    LaunchedEffect(member.doubanId) {
        val id = member.doubanId
        if (id.isNullOrBlank()) {
            loading = false
            return@LaunchedEffect
        }
        loading = true
        profile = DoubanApi.celebrity(id)
        loading = false
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = 18.dp, vertical = 28.dp),
            contentAlignment = Alignment.Center,
        ) {
            val maxDialogHeight = maxHeight - 8.dp
            Surface(
                modifier = Modifier
                    .fillMaxWidth()
                    .widthIn(max = 560.dp)
                    .heightIn(max = maxDialogHeight)
                    .onPreviewKeyEvent { event ->
                        if (event.type == KeyEventType.KeyDown) {
                            when (event.key) {
                                Key.DirectionUp -> {
                                    scrollState.dispatchRawDelta(-90f)
                                    true
                                }
                                Key.DirectionDown -> {
                                    scrollState.dispatchRawDelta(90f)
                                    true
                                }
                                else -> false
                            }
                        } else {
                            false
                        }
                    }
                    .border(1.dp, colors.hairline, RoundedCornerShape(20.dp)),
                shape = RoundedCornerShape(20.dp),
                color = colors.surface,
            ) {
                Column(
                    modifier = Modifier
                        .padding(18.dp)
                        .verticalScroll(scrollState),
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        ActorPhoto(
                            member = member,
                            size = 68.dp,
                            contentDescription = null,
                        )
                        Spacer(Modifier.width(14.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = profile?.name ?: member.name,
                                style = MaterialTheme.typography.titleLarge.copy(
                                    fontWeight = FontWeight.ExtraBold,
                                ),
                                color = colors.textPrimary,
                            )
                            val latin = profile?.latinName
                            if (!latin.isNullOrBlank()) {
                                Text(
                                    text = latin,
                                    style = MaterialTheme.typography.labelSmall,
                                    color = colors.textTertiary,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                            val role = member.character?.trim()
                            if (!role.isNullOrBlank()) {
                                Text(
                                    text = "本片角色 · $role",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = colors.brand,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                        TextButton(
                            onClick = onDismiss,
                            modifier = Modifier
                                .focusRequester(closeFocus)
                                .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false),
                        ) {
                            Text("关闭", color = colors.brand)
                        }
                    }

                    if (loading) {
                        Spacer(Modifier.height(16.dp))
                        Box(modifier = Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(24.dp),
                                strokeWidth = 2.dp,
                                color = colors.brand,
                            )
                        }
                    }

                    profile?.let { info ->
                        if (info.info.isNotEmpty()) {
                            Spacer(Modifier.height(14.dp))
                            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                info.info.take(4).forEach { (key, value) ->
                                    Row {
                                        Text(
                                            text = key,
                                            style = MaterialTheme.typography.labelSmall,
                                            color = colors.textTertiary,
                                            modifier = Modifier.width(68.dp),
                                        )
                                        Text(
                                            text = value,
                                            style = MaterialTheme.typography.bodySmall,
                                            color = colors.textSecondary,
                                            modifier = Modifier.weight(1f),
                                        )
                                    }
                                }
                            }
                        }
                        if (!info.shortInfo.isNullOrBlank()) {
                            Spacer(Modifier.height(10.dp))
                            Text(
                                text = info.shortInfo,
                                style = MaterialTheme.typography.bodySmall,
                                color = colors.textSecondary,
                                maxLines = 3,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        if (info.works.isNotEmpty()) {
                            Spacer(Modifier.height(14.dp))
                            Text(
                                text = "代表作品",
                                style = MaterialTheme.typography.labelLarge.copy(
                                    fontWeight = FontWeight.Bold,
                                ),
                                color = colors.textPrimary,
                            )
                            Spacer(Modifier.height(4.dp))
                            info.works.take(10).forEach { work ->
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(vertical = 6.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                ) {
                                    Column(modifier = Modifier.weight(1f)) {
                                        Text(
                                            text = work.title,
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = colors.textPrimary,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                        val meta = listOfNotNull(
                                            work.year,
                                            work.rating?.let { "★ $it" },
                                            work.role,
                                        ).joinToString(" · ")
                                        if (meta.isNotBlank()) {
                                            Text(
                                                text = meta,
                                                style = MaterialTheme.typography.labelSmall,
                                                color = colors.textTertiary,
                                                maxLines = 1,
                                                overflow = TextOverflow.Ellipsis,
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
    }
}

/**
 * 剧情简介：默认折叠 3~4 行，溢出时才给「展开 / 收起」。
 *
 * <p>简介长度差异极大（有的站点只有一句话，有的两三千字），所以按钮只在
 * 真正被截断时出现，短简介不会多一行无意义文字。</p>
 */
@Composable
private fun IntroBlock(text: String, wide: Boolean) {
    val colors = CatClaw.colors
    var expanded by remember { mutableStateOf(false) }
    var overflow by remember { mutableStateOf(false) }
    val collapsedLines = if (wide) 4 else 3

    Column(modifier = Modifier.fillMaxWidth()) {
        Text(
            text = text,
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
            maxLines = if (expanded) Int.MAX_VALUE else collapsedLines,
            overflow = TextOverflow.Ellipsis,
            onTextLayout = { result ->
                if (!expanded) overflow = result.hasVisualOverflow
            },
        )
        if (overflow) {
            Text(
                text = if (expanded) "收起" else "展开",
                style = MaterialTheme.typography.labelSmall,
                color = colors.brand,
                modifier = Modifier
                    .padding(top = 2.dp)
                    .clip(RoundedCornerShape(4.dp))
                    .focusRing(RoundedCornerShape(4.dp), scaleOnFocus = false)
                    .clickableNoRipple { expanded = !expanded }
                    .padding(horizontal = 2.dp, vertical = 1.dp),
            )
        }
    }
}

/**
 * 线路选择下拉框（替代原来的一排线路芯片）。
 *
 * <p>线路多的订阅（实测有 6~8 条）芯片会横向溢出并把「共 N 集」挤出去；
 * 折叠成一个按钮后宽度恒定。只有一条线路时按钮不可点，也不显示箭头。</p>
 */
@Composable
private fun SourceDropdown(
    sources: List<VodPlaySource>,
    selectedIndex: Int,
    onSelect: (Int) -> Unit,
) {
    val colors = CatClaw.colors
    var expanded by remember { mutableStateOf(false) }
    val current = sources.getOrNull(selectedIndex) ?: sources.firstOrNull() ?: return
    val switchable = sources.size > 1

    Box {
        Row(
            modifier = Modifier
                .clip(RoundedCornerShape(Radius.pill))
                .background(colors.surface)
                .border(1.dp, colors.hairline, RoundedCornerShape(Radius.pill))
                .then(
                    if (switchable) {
                        Modifier.focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                    } else {
                        Modifier.focusProperties { canFocus = false }
                    }
                )
                .clickableNoRipple { if (switchable) expanded = true }
                .padding(start = 12.dp, end = if (switchable) 8.dp else 12.dp, top = 6.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = "线路",
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
            )
            Spacer(Modifier.width(6.dp))
            Text(
                text = current.name,
                style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.widthIn(max = 112.dp),
            )
            if (switchable) {
                Spacer(Modifier.width(4.dp))
                Icon(
                    imageVector = Icons.Default.ExpandMore,
                    contentDescription = "切换线路",
                    tint = colors.textSecondary,
                    modifier = Modifier.size(16.dp),
                )
            }
        }
        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false },
            modifier = Modifier.background(colors.surfaceElevated),
        ) {
            sources.forEachIndexed { index, source ->
                val selected = index == selectedIndex
                DropdownMenuItem(
                    text = {
                        Text(
                            text = "${source.name} · ${source.episodes.size}集",
                            style = MaterialTheme.typography.labelMedium,
                            color = if (selected) colors.brand else colors.textPrimary,
                        )
                    },
                    trailingIcon = {
                        if (selected) {
                            Icon(
                                imageVector = Icons.Default.Check,
                                contentDescription = null,
                                tint = colors.brand,
                                modifier = Modifier.size(16.dp),
                            )
                        }
                    },
                    onClick = {
                        expanded = false
                        onSelect(index)
                    },
                )
            }
        }
    }
}

/**
 * 详情页内嵌播放窗口：竖屏 16:9，横屏降低高度铺满，控制条支持进度/暂停/全屏。
 *
 * <p>竖屏详情页里它还是「悬浮小窗」本体：向上滑动看选集时由父层缩成右上角小窗，
 * 点击小窗回到顶部放大，把 小窗拖走则停止并释放播放器（不是暂停）。</p>
 */
@Composable
private fun DetailPlayer(
    container: AppContainer,
    item: VodItem,
    source: VodPlaySource,
    /** 当前线路在 sources 里的下标：交接给全屏页时用来校验是不是同一条线路。 */
    sourceIndex: Int,
    episodeIndex: Int,
    playSignal: Int,
    startPositionMs: Long,
    wide: Boolean,
    /** 自动连播计数：变化说明本次起播是上一集播完自动切的，控制条保持隐藏。 */
    autoNextSignal: Int,
    onFullscreen: (Int, Long) -> Unit,
    onRecover: (() -> Unit)? = null,
    /** 当前集播完时的回调（父层决定是否有下一集；是否连播由 Prefs.autoNext 控制）。 */
    onEnded: () -> Unit,
    /** 父层给的定位/尺寸修饰（竖屏浮层用：大窗跟随滚动、小窗钉在右上角）。 */
    modifier: Modifier = Modifier,
    /** true = 已缩成悬浮小窗：隐藏大窗控制层，点击回到大窗，拖动可滑走。 */
    mini: Boolean = false,
    /** 小窗被点击（回到顶部把播放窗口放大回原位）。 */
    onMiniTap: () -> Unit = {},
    /** 播放器是否存在发生变化（父层据此判断能不能进小窗）。 */
    onActiveChanged: (Boolean) -> Unit = {},
    /** 大窗实测高度（父层用等高占位项撑住列表版面）。 */
    onFrameHeightChanged: (Dp) -> Unit = {},
) {
    val colors = CatClaw.colors
    val context = LocalContext.current
    val focusManager = LocalFocusManager.current
    val episode = source.episodes.getOrNull(episodeIndex)
    val targetKey = "${source.name}#$episodeIndex"
    /**
     * 全屏播放页按返回时交回的「同一个 ExoPlayer + 解析结果」。
     * 命中就直接挂在预览的 PlayerView 上继续播/保持暂停，不解析、不 seek、不重建。
     */
    val initialHandoff = remember {
        container.consumePlayerReturn(item, sourceIndex, episodeIndex)
    }
    var player by remember { mutableStateOf<ExoPlayer?>(initialHandoff?.player) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }
    var preparedKey by remember { mutableStateOf(if (initialHandoff != null) targetKey else null) }
    /** 已解析好的播放请求：点全屏时连同播放器一起交给播放页，避免二次解析。 */
    var preparedReq by remember { mutableStateOf<PlayRequest?>(initialHandoff?.request) }
    /** 内嵌播放器的监听器：交接时摘掉，免得详情页还在收全屏页的事件。 */
    var previewListener by remember { mutableStateOf<Player.Listener?>(null) }
    /** 播放器已交给全屏页：销毁时不能再 release，否则全屏画面会直接断掉。 */
    var handedOff by remember { mutableStateOf(false) }
    /** 切后台前本来在播（含缓冲）才在回来时恢复；主动暂停 / 播完不恢复。 */
    var resumeOnReturn by remember { mutableStateOf(false) }
    var resolving by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var playing by remember { mutableStateOf(initialHandoff?.playing ?: false) }
    var controlsVisible by remember { mutableStateOf(true) }
    /** 遥控器焦点在进度条上时，上下键要能离开 Slider，不能被它吞掉。 */
    var seekFocused by remember { mutableStateOf(false) }
    var previewFocused by remember { mutableStateOf(false) }
    val giantPlayFocus = remember { FocusRequester() }
    val seekFocus = remember { FocusRequester() }
    val fullscreenFocus = remember { FocusRequester() }
    val previewFocus = remember { FocusRequester() }
    var controlsFocused by remember { mutableStateOf(false) }
    var positionMs by remember { mutableLongStateOf(initialHandoff?.positionMs ?: 0L) }
    var durationMs by remember {
        mutableLongStateOf(initialHandoff?.player?.duration?.coerceAtLeast(0L) ?: 0L)
    }
    var lastPreviewHistoryAt by remember { mutableLongStateOf(0L) }
    var startSignal by remember { mutableIntStateOf(0) }
    var retrySignal by remember { mutableIntStateOf(0) }
    /** 上次看到的自动连播计数：用来区分「用户点的起播」和「播完自动切的」。 */
    var lastAutoSignal by remember { mutableIntStateOf(autoNextSignal) }
    /** 视频宽高比（w/h）；null = 还没拿到画面尺寸。竖屏视频用它撑大预览窗口。 */
    var videoAspect by remember {
        val size = initialHandoff?.player?.videoSize
        mutableStateOf(
            size?.takeIf { it.width > 0 && it.height > 0 }
                ?.let { it.width.toFloat() / it.height }
        )
    }
    /** 首轮组合若已接管全屏交回的播放器，这条效果只补状态/监听，不替用户 play 或 pause。 */
    var adoptedJustNow by remember { mutableStateOf(initialHandoff != null) }
    val subtitleScale = remember { Prefs.subtitleScale(context) }
    val subtitlePosition = remember { Prefs.subtitlePosition(context) }
    val subtitleStyle = remember { Prefs.subtitleStyle(context) }
    val density = LocalDensity.current
    val playerScope = rememberCoroutineScope()
    val dismissThresholdPx = with(density) { DetailMiniPlayerRules.DISMISS_DP.dp.toPx() }
    /** 小窗被拖动时的位移（像素）；松手未达阈值弹回原位。 */
    val dragOffset = remember { Animatable(Offset.Zero, Offset.VectorConverter) }

    // 有没有播放器通知父层：只有确实持有播放器（在播 / 暂停 / 缓冲）才允许缩成小窗
    LaunchedEffect(player != null) { onActiveChanged(player != null) }
    // 每次进入 / 离开小窗都把拖动位移清零，避免带着上次的偏移回来
    LaunchedEffect(mini) { dragOffset.snapTo(Offset.Zero) }

    fun savePreviewHistory(force: Boolean = false) {
        if (item.sourceKey == "push" || item.sourceKey == "local") return
        val p = player ?: return
        val pos = p.currentPosition.coerceAtLeast(0L)
        if (!force && pos < 3_000L) return
        runCatching {
            container.db.upsertHistory(
                item,
                source.name,
                episode?.name.orEmpty(),
                pos,
                p.duration.coerceAtLeast(0L),
                keepMax = Prefs.historyLimit(context),
                mergeSameName = Prefs.historyMerge(context),
            )
        }
        lastPreviewHistoryAt = System.currentTimeMillis()
    }

    /**
     * 小窗被滑走：停止并释放播放器（不是暂停），回到未起播的封面态。
     * 之后点列表里的集数（或大窗中央的播放键）会重新解析起播。
     */
    fun stopPlaybackOnDismiss() {
        val p = player
        savePreviewHistory(force = true)
        previewListener?.let { old -> runCatching { p?.removeListener(old) } }
        previewListener = null
        playerView?.player = null
        if (p != null) {
            runCatching { p.stop() }
            runCatching { p.release() }
        }
        player = null
        preparedKey = null
        preparedReq = null
        playing = false
        resolving = false
        error = null
        positionMs = 0L
        durationMs = 0L
        controlsVisible = true
    }

    DisposableEffect(Unit) {
        onDispose {
            savePreviewHistory(force = true)
            playerView?.player = null
            // 交接给全屏页的播放器由播放页负责释放：这里 release 会让全屏画面当场断流
            if (!handedOff) player?.release()
            player = null
            previewListener = null
        }
    }

    // 锁屏 / 切后台暂停，和全屏播放器一致；回来时恢复切走前正在播的预览（已交给全屏页的播放器归播放页管）
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        if (handedOff) return@LifecycleEventEffect
        val p = player
        resumeOnReturn = p != null &&
            PlaybackRules.shouldResumeOnReturn(p.playWhenReady, p.playbackState)
        player?.pause()
    }
    LifecycleEventEffect(Lifecycle.Event.ON_START) {
        if (handedOff) {
            resumeOnReturn = false
            return@LifecycleEventEffect
        }
        val shouldResume = resumeOnReturn
        resumeOnReturn = false
        if (!shouldResume) return@LifecycleEventEffect
        val p = player ?: return@LifecycleEventEffect
        if (p.playbackState == Player.STATE_IDLE || p.playbackState == Player.STATE_ENDED) {
            return@LifecycleEventEffect
        }
        p.play()
    }

    fun bindPreviewListener(target: ExoPlayer) {
        previewListener?.let { old -> runCatching { target.removeListener(old) } }
        val listener = object : Player.Listener {
            override fun onIsPlayingChanged(isPlaying: Boolean) {
                playing = isPlaying
            }

            override fun onVideoSizeChanged(videoSize: VideoSize) {
                if (videoSize.width > 0 && videoSize.height > 0) {
                    videoAspect = videoSize.width.toFloat() / videoSize.height
                }
            }

            override fun onPlaybackStateChanged(playbackState: Int) {
                if (playbackState == Player.STATE_READY) {
                    durationMs = target.duration.coerceAtLeast(0)
                }
                // 内嵌预览也要自动连播（以前只有全屏 PlayerScreen 处理 ENDED）
                if (playbackState == Player.STATE_ENDED && Prefs.autoNext(context)) {
                    onEnded()
                }
            }

            override fun onPlayerError(e: PlaybackException) {
                error = "播放失败：${e.errorCodeName}"
                playing = false
            }
        }
        target.addListener(listener)
        previewListener = listener
        // 接管来的播放器可能已经处于播放/暂停/缓冲态，监听器不会补发本轮状态，显式对齐。
        playing = target.isPlaying
        positionMs = target.currentPosition.coerceAtLeast(0L)
        durationMs = target.duration.coerceAtLeast(0L)
        target.videoSize.takeIf { it.width > 0 && it.height > 0 }?.let {
            videoAspect = it.width.toFloat() / it.height
        }
    }

    LaunchedEffect(targetKey, playSignal, startSignal, retrySignal) {
        if (adoptedJustNow) {
            adoptedJustNow = false
            val adopted = player
            if (adopted != null && preparedKey == targetKey) {
                bindPreviewListener(adopted)
                // 全屏交回时可能正暂停在某个位置：保留它的 playWhenReady，不替用户起播。
                // 父层残留的旧 playSignal 也不能让它跳过/覆盖这个状态。
                return@LaunchedEffect
            }
        }
        if (playSignal == 0 && startSignal == 0 && retrySignal == 0) return@LaunchedEffect
        // 自动连播切过来的这一集：起播时不要弹出控制条（像主流播放器那样直接看画面）
        val autoStarted = autoNextSignal != lastAutoSignal
        lastAutoSignal = autoNextSignal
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
        // 自动连播：起播前就把控制条藏掉，避免新视频一出来就弹进度条
        controlsVisible = !autoStarted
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
            bindPreviewListener(p)
            player = p
            playerView?.player = p
            preparedKey = targetKey
            preparedReq = req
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
            if (System.currentTimeMillis() - lastPreviewHistoryAt >= 5_000L) {
                savePreviewHistory()
            }
            delay(500)
        }
    }

    /**
     * 进全屏：把**正在播的播放器**连同解析结果交给播放页。
     *
     * <p>这里不 pause、也不让播放页重新解析：以前是一条「释放播放器 → 全屏页再跑一遍
     * playerContent → 建新播放器 → seek 回去」的路，中间黑屏重新缓冲，看起来像重放了一遍。
     * 现在同一条流不重开，点下去画面/声音直接接管。</p>
     */
    fun openFullscreen() {
        val p = player
        val req = preparedReq
        val position = p?.currentPosition?.coerceAtLeast(0L) ?: positionMs
        if (p != null && req != null) {
            handedOff = true
            previewListener?.let { runCatching { p.removeListener(it) } }
            previewListener = null
            // 先解绑画面：一个 ExoPlayer 只有一块 Surface，播放页接上后立刻重新出画
            playerView?.player = null
            container.offerPlayerHandoff(
                com.catclaw.video.app.PlayerHandoff(
                    player = p,
                    request = req,
                    sourceKey = item.sourceKey,
                    itemId = item.id,
                    sourceIndex = sourceIndex,
                    episodeIndex = episodeIndex,
                    positionMs = position,
                    // 用 playWhenReady 而不是 isPlaying：正在缓冲时也算「用户想播」，
                    // 否则全屏页会误判成暂停、停在黑屏上要用户再点一次。
                    playing = p.playWhenReady,
                )
            )
        } else {
            // 还没有播放器（例如解析失败/未起播）：保持原行为，让播放页自己解析
            player?.pause()
        }
        onFullscreen(episodeIndex, position)
    }

    // 播放中 4 秒后自动隐藏控制条（与全屏播放器一致）；触摸画面可再次唤出
    LaunchedEffect(controlsVisible, playing, controlsFocused) {
        if (controlsVisible && playing && !controlsFocused) {
            delay(4000)
            controlsVisible = false
        }
    }

    // ── 预览窗口尺寸 ────────────────────────────────────────────
    // 横屏视频：维持 16:9（宽屏设备压到 340dp）。
    // 比 16:9 更"窄"的视频（短剧 9:16、1:1、4:3…）：像主流播放器那样按
    // 视频比例给高度 —— 最多占屏幕 62%，宽度铺满、左右留黑边，
    // 避免把竖屏画面塞进 16:9 的小框里看不清。
    val config = LocalConfiguration.current
    val screenW = config.screenWidthDp.dp
    val screenH = config.screenHeightDp.dp
    val aspect = videoAspect
    val adaptFrame = !mini && config.orientation == Configuration.ORIENTATION_PORTRAIT &&
        aspect != null && aspect < 16f / 9f
    val frame = when {
        mini -> Modifier.fillMaxSize()
        adaptFrame -> {
            // adaptFrame 成立时 aspect 已非空
            val h = minOf(screenH * 0.62f, screenW / aspect)
            Modifier.height(h)
        }
        wide -> Modifier.height(340.dp)
        else -> Modifier.aspectRatio(16f / 9f)
    }

    val miniShape = RoundedCornerShape(Radius.sm)
    val previewInteraction = Modifier
        .focusRequester(previewFocus)
        .focusable()
        .onFocusChanged { previewFocused = it.isFocused }
        .onPreviewKeyEvent { event ->
            if (event.type == KeyEventType.KeyDown &&
                (event.key == Key.DirectionCenter || event.key == Key.Enter || event.key == Key.NumPadEnter)
            ) {
                openFullscreen()
                true
            } else {
                false
            }
        }
        .border(2.dp, if (previewFocused) colors.brand else Color.Transparent, miniShape)

    val rootModifier = (if (mini) {
        modifier
            .offset {
                IntOffset(dragOffset.value.x.roundToInt(), dragOffset.value.y.roundToInt())
            }
            .shadow(6.dp, miniShape)
            .clip(miniShape)
            .background(Color.Black)
            .border(1.dp, Color.White.copy(alpha = 0.18f), miniShape)
    } else {
        modifier
            .fillMaxWidth()
            .then(frame)
            .background(Color.Black)
            .onSizeChanged { size ->
                // 实测高度回填给父层的等高占位项（竖屏视频比 16:9 更高）；小窗尺寸不参与占位
                if (size.height > 0) onFrameHeightChanged(with(density) { size.height.toDp() })
            }
    }).then(previewInteraction)

    // 播放器一就绪就把遥控焦点放到画面上：确认键直接全屏，不必先猜焦点在哪。
    LaunchedEffect(player != null) {
        if (player != null) {
            runCatching { previewFocus.requestFocus() }
        }
    }

    val canControl = !resolving && error == null
    Box(modifier = rootModifier) {
        if (player != null) {
            AndroidView(
                factory = { ctx ->
                    // 预览固定用 TextureView：要跟着列表移动 / 缩成圆角悬浮小窗，
                    // SurfaceView 的独立图层做不了可靠的裁剪与叠层。
                    (LayoutInflater.from(ctx).inflate(R.layout.view_player_texture, null, false) as PlayerView).apply {
                        useController = false
                        // 预览播放期间保持屏幕常亮（外层应用窗口同样带 KEEP_SCREEN_ON）。
                        keepScreenOn = true
                        setBackgroundColor(android.graphics.Color.BLACK)
                        initialHandoff?.let { resizeMode = it.resizeMode }
                        applySubtitleStyle(this, subtitleScale, subtitlePosition, subtitleStyle)
                    }
                },
                update = { view ->
                    applySubtitleStyle(view, subtitleScale, subtitlePosition, subtitleStyle)
                    playerView = view
                    initialHandoff?.let { view.resizeMode = it.resizeMode }
                    // 已交接给全屏页：退场动画期间不许再抢回 Surface，否则全屏会黑屏
                    if (!handedOff) view.player = player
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

        if (mini) {
            // 小窗手势层压在画面之上（AndroidView 是真实 View，触摸统一由 Compose 这层接）：
            // 点一下 = 回到顶部放大回大窗；拖动跟手，松手没到阈值就弹回，
            // 拖得够远 = 滑走 → 停止并释放播放器（不是暂停）
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .pointerInput(Unit) {
                        detectDragGestures(
                            onDrag = { change, dragAmount ->
                                change.consume()
                                playerScope.launch { dragOffset.snapTo(dragOffset.value + dragAmount) }
                            },
                            onDragEnd = {
                                val offset = dragOffset.value
                                if (DetailMiniPlayerRules.shouldDismiss(offset.getDistance(), dismissThresholdPx)) {
                                    playerScope.launch {
                                        val distance = offset.getDistance()
                                        val dir = if (distance > 0f) {
                                            Offset(offset.x / distance, offset.y / distance)
                                        } else {
                                            Offset(1f, 0f)
                                        }
                                        dragOffset.animateTo(dir * 1600f, tween(140))
                                        stopPlaybackOnDismiss()
                                        dragOffset.snapTo(Offset.Zero)
                                    }
                                } else {
                                    playerScope.launch { dragOffset.animateTo(Offset.Zero, spring()) }
                                }
                            },
                            onDragCancel = {
                                playerScope.launch { dragOffset.animateTo(Offset.Zero, spring()) }
                            },
                        )
                    }
                    .clickableNoRipple { onMiniTap() },
            )
        }

        // 点击视频区域显隐控制条（小窗形态没有大窗控制层：点小窗 = 回到大窗）
        if (!mini) Box(
            modifier = Modifier
                .fillMaxSize()
                .pointerInput(Unit) {
                    detectTapGestures { controlsVisible = !controlsVisible }
                },
        )

        // 顶部信息条跟着控制条一起显示隐藏：播放中只留画面，
        // 触摸一下画面（或暂停）才出现，避免一直挂着挡画面。
        // 全屏入口只保留底部控制条右侧那一个，这里不再重复放「全屏」按钮。
        if (!mini && episode != null && (controlsVisible || !playing)) {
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

        when {
            // 小窗形态不叠加大窗控制层：只留画面（换集解析中转个小圈）
            mini -> if (resolving) {
                CircularProgressIndicator(
                    color = colors.brand,
                    strokeWidth = 2.dp,
                    modifier = Modifier.align(Alignment.Center).size(22.dp),
                )
            }

            resolving -> Column(
                modifier = Modifier.align(Alignment.Center),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                CircularProgressIndicator(
                    color = colors.brand,
                    modifier = Modifier.size(34.dp),
                )
                Spacer(Modifier.height(8.dp))
                Text(
                    text = "正在加载线路…",
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.85f),
                )
            }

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
                if (onRecover != null) {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = "换源搜索",
                        style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
                        color = colors.brand,
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .focusRing(RoundedCornerShape(6.dp), scaleOnFocus = false)
                            .clickable(onClick = onRecover)
                            .padding(horizontal = 10.dp, vertical = 5.dp),
                    )
                }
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
                modifier = Modifier
                    .align(Alignment.Center)
                    .focusRequester(giantPlayFocus)
                    .focusProperties { down = seekFocus },
            )
        }

        if (!mini && (controlsVisible || !playing)) {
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
                    .padding(start = 6.dp, end = 6.dp, top = 18.dp, bottom = 2.dp)
                    .onFocusChanged { controlsFocused = it.hasFocus }
                    .onPreviewKeyEvent { event ->
                        if (seekFocused && event.type == KeyEventType.KeyDown) {
                            when (event.key) {
                                Key.DirectionUp -> {
                                    focusManager.moveFocus(FocusDirection.Up)
                                    true
                                }
                                Key.DirectionDown -> {
                                    fullscreenFocus.requestFocus()
                                    true
                                }
                                else -> false
                            }
                        } else {
                            false
                        }
                    },
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(
                    modifier = Modifier
                        .size(34.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                        .clickableNoRipple(enabled = canControl) {
                            val p = player
                            if (p == null) startSignal++ else if (p.isPlaying) p.pause() else p.play()
                            controlsVisible = true
                        },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = if (playing) Icons.Default.Pause else Icons.Default.PlayArrow,
                        contentDescription = if (playing) "暂停" else "播放",
                        tint = if (canControl) Color.White else Color.White.copy(alpha = 0.35f),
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
                    modifier = Modifier
                        .weight(1f)
                        .padding(horizontal = 6.dp)
                        .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                        .focusRequester(seekFocus)
                        .onFocusChanged { seekFocused = it.isFocused },
                    thumb = { DotSliderThumb(color = CatClaw.colors.brand) },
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
                        .focusRequester(fullscreenFocus)
                        .focusRing(RoundedCornerShape(Radius.pill), scaleOnFocus = false)
                        .clickableNoRipple {
                            openFullscreen()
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
private fun EpisodeCell(
    text: String,
    highlighted: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val bringIntoView = remember { BringIntoViewRequester() }
    val cellScope = rememberCoroutineScope()
    Box(
        modifier = modifier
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
            .bringIntoViewRequester(bringIntoView)
            .onFocusChanged {
                if (it.isFocused) {
                    cellScope.launch { bringIntoView.bringIntoView() }
                }
            }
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
