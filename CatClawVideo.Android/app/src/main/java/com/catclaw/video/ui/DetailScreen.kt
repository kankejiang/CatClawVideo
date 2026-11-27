package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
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
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil.compose.AsyncImage
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CountTag
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.Panel
import com.catclaw.video.ui.components.PosterThumb
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.SecondaryButton
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.episodeLabel
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.episodeColumns
import com.catclaw.video.ui.theme.rememberWidthClass
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 详情页：信息 + 线路 + 剧集。
 *
 * <p>布局在 720dp 以上切成两栏（左：封面与元信息、右：线路与剧集），
 * 手机上保持单列滚动。剧集超过 40 集时单列 Flow 会掉帧，所以统一用
 * LazyVerticalGrid 承载（表头用 span 占满整行）。</p>
 *
 * <p>「继续观看」是这一页的主按钮：命中历史记录时直接给出「看到第 X 集 · 12:34」，
 * 点一下从上次位置续播，不需要用户自己找集。</p>
 */
@Composable
fun DetailScreen(
    container: AppContainer,
    item: VodItem,
    onBack: () -> Unit,
    onPlay: (VodItem, VodPlaySource, VodEpisode, Int, Long) -> Unit,
) {
    val colors = CatClaw.colors
    val scope = rememberCoroutineScope()
    val widthClass = rememberWidthClass()
    val wide = LocalConfiguration.current.screenWidthDp >= 720

    var sources by remember { mutableStateOf<List<VodPlaySource>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    var selectedSourceIndex by remember { mutableIntStateOf(0) }
    var favorite by remember { mutableStateOf(false) }
    var resume by remember { mutableStateOf<VideoDatabase.HistoryRow?>(null) }
    var resumeEpisodeIndex by remember { mutableIntStateOf(-1) }

    val currentSource = sources.getOrNull(selectedSourceIndex)
    val episodes = currentSource?.episodes.orEmpty()
    val resumeEpisode = episodes.getOrNull(resumeEpisodeIndex)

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
        // 命中历史记录时，把线路与集定位到上次那一集（按同名集名匹配）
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
                subtitle = item.siteName ?: "详情",
                onBack = onBack,
                actions = {
                    IconButton(onClick = { toggleFavorite() }) {
                        Icon(
                            imageVector = if (favorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                            contentDescription = if (favorite) "取消收藏" else "收藏",
                            tint = if (favorite) colors.favorite else colors.textSecondary,
                        )
                    }
                },
            )
        },
    ) {
        when {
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
                Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(widthClass.episodeColumns),
                        modifier = Modifier.fillMaxWidth().widthIn(max = 1080.dp),
                        contentPadding = PaddingValues(
                            start = Space.screenH,
                            end = Space.screenH,
                            bottom = Space.xxl,
                        ),
                        horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        verticalArrangement = Arrangement.spacedBy(Space.sm),
                    ) {
                        item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
                            DetailHeader(
                                item = item,
                                wide = wide,
                                resumeText = resume?.let {
                                    "上次看到 ${it.episodeName.orEmpty()} · ${formatPosition(it.positionMs)}"
                                },
                                primaryText = when {
                                    resumeEpisode != null -> "继续观看"
                                    else -> "播放"
                                },
                                onPrimary = {
                                    val epIndex = if (resumeEpisode != null) resumeEpisodeIndex else 0
                                    val ep = episodes.getOrNull(epIndex)
                                    if (ep != null) {
                                        val startAt = if (resumeEpisode != null) {
                                            resume?.positionMs ?: 0L
                                        } else {
                                            0L
                                        }
                                        onPlay(item, currentSource, ep, epIndex, startAt)
                                    }
                                },
                                favorite = favorite,
                                onToggleFavorite = { toggleFavorite() },
                            )
                        }

                        // 线路选择：多于一条才显示
                        if (sources.size > 1) {
                            item(span = { GridItemSpan(maxLineSpan) }, key = "lines") {
                                Column(modifier = Modifier.padding(top = Space.lg)) {
                                    SectionHeader(
                                        title = "播放线路",
                                        subtitle = "共 ${sources.size} 条，播不动可换线",
                                    )
                                    Spacer(Modifier.height(Space.sm))
                                    LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                                        listItemsIndexed(sources) { index, source ->
                                            CatClawChip(
                                                text = source.name,
                                                selected = index == selectedSourceIndex,
                                                trailingText = "${source.episodes.size}集",
                                                onClick = { selectedSourceIndex = index },
                                            )
                                        }
                                    }
                                }
                            }
                        }

                        item(span = { GridItemSpan(maxLineSpan) }, key = "episodes-title") {
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(top = Space.lg, bottom = Space.xs),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    text = "选集",
                                    style = MaterialTheme.typography.titleMedium,
                                    color = colors.textPrimary,
                                )
                                Spacer(Modifier.width(Space.sm))
                                CountTag("${episodes.size} 集")
                                Spacer(Modifier.weight(1f))
                                if (resumeEpisode != null) {
                                    Text(
                                        text = "上次看到 ${formatPosition(resume?.positionMs ?: 0L)}",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = colors.brand,
                                    )
                                }
                            }
                        }

                        itemsIndexed(episodes, key = { index, ep -> "$selectedSourceIndex#$index#${ep.name}" }) { index, ep ->
                            EpisodeCell(
                                text = episodeLabel(ep.name, index),
                                highlighted = index == resumeEpisodeIndex,
                                onClick = {
                                    val startAt = if (index == resumeEpisodeIndex) resume?.positionMs ?: 0L else 0L
                                    onPlay(item, currentSource, ep, index, startAt)
                                },
                            )
                        }
                    }
                }
            }
        }
    }
}

@OptIn(androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
private fun DetailHeader(
    item: VodItem,
    wide: Boolean,
    resumeText: String?,
    primaryText: String,
    onPrimary: () -> Unit,
    favorite: Boolean,
    onToggleFavorite: () -> Unit,
) {
    val colors = CatClaw.colors
    Panel(modifier = Modifier.fillMaxWidth().padding(top = Space.sm)) {
        Row {
            CoverImage(
                url = item.cover,
                contentDescription = item.title,
                modifier = Modifier
                    .width(if (wide) 132.dp else 100.dp)
                    .aspectRatio(Sizes.posterAspect)
                    .clip(CatClawShape.poster)
                    .border(1.dp, colors.hairline, CatClawShape.poster),
            )
            Spacer(Modifier.width(Space.md))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = item.title,
                    style = MaterialTheme.typography.titleLarge,
                    color = colors.textPrimary,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                Spacer(Modifier.height(Space.xs))
                val meta = listOfNotNull(
                    item.year?.takeIf { it.isNotBlank() },
                    item.area?.takeIf { it.isNotBlank() },
                    item.category?.takeIf { it.isNotBlank() },
                ).joinToString(" · ")
                if (meta.isNotEmpty()) {
                    Text(
                        text = meta,
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textTertiary,
                        maxLines = 1,
                    )
                }
                if (!item.remarks.isNullOrBlank()) {
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = item.remarks,
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textSecondary,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                if (item.score > 0) {
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "评分 ${"%.1f".format(item.score)}",
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.rating,
                    )
                }
                Spacer(Modifier.height(Space.md))
                // 用 FlowRow 而不是 Row：窄屏上「播放 / 收藏」放不下时会换行，
                // 而不是把「收藏」压成半个字（真机 1440x3200 上出现过）。
                androidx.compose.foundation.layout.FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    PrimaryButton(
                        text = primaryText,
                        icon = Icons.Default.PlayArrow,
                        onClick = onPrimary,
                        height = Sizes.buttonSmall + 4.dp,
                    )
                    SecondaryButton(
                        text = if (favorite) "已收藏" else "收藏",
                        icon = if (favorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                        onClick = onToggleFavorite,
                        height = Sizes.buttonSmall + 4.dp,
                    )
                }
                if (!resumeText.isNullOrBlank()) {
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = resumeText,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.brand,
                        maxLines = 1,
                    )
                }
            }
        }
    }
}

@Composable
private fun EpisodeCell(text: String, highlighted: Boolean, onClick: () -> Unit) {
    val colors = CatClaw.colors
    Box(
        modifier = Modifier
            .height(44.dp)
            .clip(RoundedCornerShape(Radius.sm))
            .background(if (highlighted) colors.brandSoft else colors.surface)
            .border(
                1.dp,
                if (highlighted) colors.brand else colors.hairline,
                RoundedCornerShape(Radius.sm),
            )
            .clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelMedium,
            color = if (highlighted) colors.brand else colors.textSecondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = Space.xs),
        )
    }
}

@Composable
private fun DetailSkeleton(wide: Boolean) {
    Column(modifier = Modifier.padding(Space.screenH)) {
        Row {
            PosterThumb(cover = null, width = if (wide) 132.dp else 100.dp)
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
