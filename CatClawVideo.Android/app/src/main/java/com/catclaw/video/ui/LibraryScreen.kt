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
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.History
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Subscriptions
import androidx.compose.material3.AlertDialog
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
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.components.CatClawConfirmDialog
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawSegmentedTabs
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ListSkeleton
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.PosterCard
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.UpdateCountBadge
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 「我的」：账号卡 + 统计 + 快捷入口 + 继续观看/收藏。
 *
 * <p>观看记录与收藏是同一个观看路径的两个入口，用分段控件切换；
 * 快捷入口里只放真实可用的四件事（源配置、设置、清空记录、关于）。</p>
 */
@Composable
fun LibraryScreen(
    container: AppContainer,
    bottomBar: (@Composable () -> Unit)?,
    landscape: Boolean,
    onOpenItem: (VodItem) -> Unit,
    onOpenSources: () -> Unit,
    onOpenSettings: () -> Unit,
    onOpenAbout: () -> Unit,
    onGoHome: () -> Unit,
) {
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()
    var tab by remember { mutableIntStateOf(0) }
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var favorites by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var confirmClear by remember { mutableStateOf(false) }
    val videoUpdates by container.videoUpdates.updates.collectAsStateWithLifecycle()
    val updateTotal = videoUpdates.values.sumOf { it.newEpisodes }
    val updatedFilmCount = videoUpdates.values.count { it.newEpisodes > 0 }
    suspend fun reload() {
        history = container.watchHistory(200)
        favorites = withContext(Dispatchers.IO) {
            runCatching { container.db.listFavorites() }.getOrDefault(emptyList())
        }
        loaded = true
    }

    var tick by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { tick++ }
    LaunchedEffect(tick) { reload() }

    CatClawScreen(
        topBar = {
            if (!landscape) {
                CatClawTopBar(
                    title = "我的",
                    subtitle = "LOCAL LIBRARY",
                )
            }
        },
        bottomBar = bottomBar,
    ) {
        val openRow: (VideoDatabase.HistoryRow) -> Unit = { row ->
            onOpenItem(
                VodItem(
                    id = row.itemId,
                    sourceKey = row.sourceKey,
                    title = row.title,
                    cover = row.cover,
                    year = row.year,
                )
            )
        }
        val removeRow: (VideoDatabase.HistoryRow) -> Unit = { row ->
            scope.launch {
                withContext(Dispatchers.IO) {
                    container.db.deleteHistory(row.sourceKey, row.itemId)
                }
                container.videoUpdates.pruneToLibrary()
                reload()
                snackbar.show("已删除这条观看记录")
            }
        }

        if (landscape) {
            // 横屏：左侧本地资料与入口固定，右侧独立滚动观看记录/收藏
            Row(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(start = Space.screenH, end = Space.screenH, top = Space.xs),
                horizontalArrangement = Arrangement.spacedBy(Space.lg),
            ) {
                // 左栏固定，不参与影片列表滚动；滚动只发生在右侧记录/收藏区域。
                Column(
                    modifier = Modifier.width(360.dp).fillMaxHeight(),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    LibraryHeader(
                        favoriteCount = favorites.size,
                        historyCount = history.size,
                        updateTotal = updateTotal,
                        updatedFilmCount = updatedFilmCount,
                        onOpenSources = onOpenSources,
                        onOpenSettings = onOpenSettings,
                        onClearHistory = {
                            if (history.isEmpty()) snackbar.show("暂无观看记录") else confirmClear = true
                        },
                        onAbout = onOpenAbout,
                    )
                }
                LazyColumn(
                    modifier = Modifier.weight(1f).fillMaxHeight(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    libraryBodyItems(
                        tab = tab,
                        onTab = { tab = it },
                        loaded = loaded,
                        history = history,
                        favorites = favorites,
                        videoUpdates = videoUpdates,
                        favoriteColumns = 4,
                        historyColumns = 3,
                        onOpenRow = openRow,
                        onRemoveRow = removeRow,
                        onGoHome = onGoHome,
                    )
                }
            }
        } else {
            LazyColumn(
                modifier = Modifier.widthIn(max = 980.dp).fillMaxSize(),
                contentPadding = PaddingValues(
                    start = Space.screenH,
                    end = Space.screenH,
                    top = Space.xs,
                    bottom = Space.xl,
                ),
                verticalArrangement = Arrangement.spacedBy(Space.sm),
            ) {
                item(key = "header") {
                    LibraryHeader(
                        favoriteCount = favorites.size,
                        historyCount = history.size,
                        updateTotal = updateTotal,
                        updatedFilmCount = updatedFilmCount,
                        onOpenSources = onOpenSources,
                        onOpenSettings = onOpenSettings,
                        onClearHistory = {
                            if (history.isEmpty()) snackbar.show("暂无观看记录") else confirmClear = true
                        },
                        onAbout = onOpenAbout,
                    )
                }
                libraryBodyItems(
                    tab = tab,
                    onTab = { tab = it },
                    loaded = loaded,
                    history = history,
                    favorites = favorites,
                    videoUpdates = videoUpdates,
                    favoriteColumns = 3,
                    historyColumns = 1,
                    onOpenRow = openRow,
                    onRemoveRow = removeRow,
                    onGoHome = onGoHome,
                )
            }
        }
    }

    if (confirmClear) {
        CatClawConfirmDialog(
            title = "清空观看记录？",
            message = "共 ${history.size} 条记录会被删除，此操作不可撤销。收藏不受影响。",
            confirmText = "清空",
            destructive = true,
            onConfirm = {
                confirmClear = false
                scope.launch {
                    withContext(Dispatchers.IO) { runCatching { container.db.clearHistory() } }
                    container.videoUpdates.pruneToLibrary()
                    reload()
                    snackbar.show("观看记录已清空")
                }
            },
            onDismiss = { confirmClear = false },
        )
    }

}

@Composable
private fun LibraryHeader(
    favoriteCount: Int,
    historyCount: Int,
    updateTotal: Int,
    updatedFilmCount: Int,
    onOpenSources: () -> Unit,
    onOpenSettings: () -> Unit,
    onClearHistory: () -> Unit,
    onAbout: () -> Unit,
) {
    val colors = CatClaw.colors
    Column(verticalArrangement = Arrangement.spacedBy(Space.sm)) {
        // 纯本地播放器不再显示头像、账号、设备型号或站点信息。
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(18.dp))
                .background(
                    Brush.linearGradient(
                        listOf(colors.surfaceElevated, colors.surface),
                    )
                )
                .border(1.dp, colors.hairline, RoundedCornerShape(18.dp))
                .padding(18.dp),
        ) {
            Text(
                text = "LOCAL LIBRARY / 本地",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 1.sp,
                ),
                color = colors.brand,
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = "本地资料库",
                style = MaterialTheme.typography.titleLarge.copy(fontWeight = FontWeight.ExtraBold),
                color = colors.textPrimary,
            )
            Spacer(Modifier.height(5.dp))
            Text(
                text = "纯本地播放，不上传观看数据。记录、收藏和文件都只保存在这台设备。",
                style = MaterialTheme.typography.labelSmall,
                color = colors.textSecondary,
            )
            if (updateTotal > 0) {
                Spacer(Modifier.height(10.dp))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(0xFFE5484D).copy(alpha = 0.10f))
                        .padding(horizontal = 10.dp, vertical = 7.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(7.dp),
                ) {
                    UpdateCountBadge(count = updateTotal, text = "更新 $updateTotal 集")
                    Text(
                        text = "$updatedFilmCount 部影片有新内容，点开详情查看后清除提醒",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.height(13.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                StatBox("$favoriteCount", "收藏", Modifier.weight(1f))
                StatBox("$historyCount", "观看记录", Modifier.weight(1f))
                StatBox("本地", "播放模式", Modifier.weight(1f))
            }
        }
        Row(
            modifier = Modifier.fillMaxWidth().padding(top = Space.xs),
            horizontalArrangement = Arrangement.spacedBy(Space.sm),
        ) {
            QuickAction(Icons.Default.Subscriptions, "订阅源", onOpenSources, Modifier.weight(1f))
            QuickAction(Icons.Default.Settings, "设置", onOpenSettings, Modifier.weight(1f))
            QuickAction(Icons.Default.DeleteOutline, "清空记录", onClearHistory, Modifier.weight(1f))
            QuickAction(Icons.Default.Info, "关于", onAbout, Modifier.weight(1f))
        }
    }
}

/**
 * 观看记录 / 收藏列表（竖屏整页、横屏右栏共用）。
 */
private fun LazyListScope.libraryBodyItems(
    tab: Int,
    onTab: (Int) -> Unit,
    loaded: Boolean,
    history: List<VideoDatabase.HistoryRow>,
    favorites: List<VideoDatabase.HistoryRow>,
    videoUpdates: Map<Pair<String, String>, VideoDatabase.VideoUpdateRow>,
    favoriteColumns: Int,
    historyColumns: Int,
    onOpenRow: (VideoDatabase.HistoryRow) -> Unit,
    onRemoveRow: (VideoDatabase.HistoryRow) -> Unit,
    onGoHome: () -> Unit,
) {
    item(key = "tabs") {
        CatClawSegmentedTabs(
            tabs = listOf("继续观看 (${history.size})", "收藏 (${favorites.size})"),
            selectedIndex = tab,
            onSelect = onTab,
            modifier = Modifier.padding(top = Space.xs),
        )
    }

    if (!loaded) {
        item(key = "loading") {
            ListSkeleton(rows = 5, thumbWidth = 108.dp)
        }
        return
    }

    if (tab == 0) {
        if (history.isEmpty()) {
            item(key = "history-empty") {
                EmptyState(
                    icon = Icons.Default.History,
                    title = "还没有观看记录",
                    description = "看过的影片会出现在这里，方便接着看",
                    actionText = "去找片",
                    onAction = onGoHome,
                )
            }
        } else if (historyColumns <= 1) {
            items(history, key = { "${it.sourceKey}#${it.itemId}" }) { row ->
                HistoryRowCard(
                    row = row,
                    newEpisodes = videoUpdates[row.sourceKey to row.itemId]?.newEpisodes ?: 0,
                    onClick = { onOpenRow(row) },
                    onRemove = { onRemoveRow(row) },
                )
            }
        } else {
            items(
                history.chunked(historyColumns),
                key = { chunk -> chunk.joinToString("|") { "${it.sourceKey}#${it.itemId}" } },
            ) { chunk ->
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    chunk.forEach { row ->
                        HistoryRowCard(
                            row = row,
                            newEpisodes = videoUpdates[row.sourceKey to row.itemId]?.newEpisodes ?: 0,
                            onClick = { onOpenRow(row) },
                            onRemove = { onRemoveRow(row) },
                            modifier = Modifier.weight(1f),
                        )
                    }
                    repeat(historyColumns - chunk.size) {
                        Spacer(Modifier.weight(1f))
                    }
                }
            }
        }
    } else {
        if (favorites.isEmpty()) {
            item(key = "fav-empty") {
                EmptyState(
                    icon = Icons.Default.FavoriteBorder,
                    title = "还没有收藏",
                    description = "在详情页点收藏，之后可以在这里找到",
                    actionText = "去找片",
                    onAction = onGoHome,
                )
            }
        } else {
            item(key = "fav-grid") {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    favorites.chunked(favoriteColumns).forEach { rowItems ->
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            rowItems.forEach { row ->
                                val newEpisodes =
                                    videoUpdates[row.sourceKey to row.itemId]?.newEpisodes ?: 0
                                Box(modifier = Modifier.weight(1f)) {
                                    PosterCard(
                                        item = VodItem(
                                            id = row.itemId,
                                            sourceKey = row.sourceKey,
                                            title = row.title,
                                            cover = row.cover,
                                        ),
                                        onClick = { onOpenRow(row) },
                                        modifier = Modifier.fillMaxWidth(),
                                    )
                                    if (newEpisodes > 0) {
                                        UpdateCountBadge(
                                            count = newEpisodes,
                                            text = "更新 +$newEpisodes",
                                            modifier = Modifier
                                                .align(Alignment.TopEnd)
                                                .padding(6.dp),
                                        )
                                    }
                                }
                            }
                            repeat(favoriteColumns - rowItems.size) {
                                Spacer(Modifier.weight(1f))
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun StatBox(value: String, label: String, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .padding(vertical = 10.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text = value,
            style = MaterialTheme.typography.titleLarge.copy(
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.ExtraBold,
            ),
            color = colors.textPrimary,
        )
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textTertiary,
        )
    }
}

@Composable
private fun QuickAction(
    icon: ImageVector,
    label: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(vertical = 11.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier
                .size(30.dp)
                .clip(RoundedCornerShape(9.dp))
                .background(colors.brandSoft),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = null, tint = colors.brand, modifier = Modifier.size(16.dp))
        }
        Spacer(Modifier.height(6.dp))
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textSecondary,
            maxLines = 1,
        )
    }
}

@Composable
private fun HistoryRowCard(
    row: VideoDatabase.HistoryRow,
    newEpisodes: Int = 0,
    onClick: () -> Unit,
    onRemove: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val fraction = if (row.durationMs > 0) {
        (row.positionMs.toFloat() / row.durationMs).coerceIn(0f, 1f)
    } else {
        0f
    }
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(12.dp))
            .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .width(108.dp)
                .aspectRatio(16f / 9f)
                .clip(RoundedCornerShape(8.dp))
                .background(colors.surfaceElevated),
        ) {
            CoverImage(
                url = row.cover,
                contentDescription = row.title,
                modifier = Modifier.fillMaxSize(),
            )
            Box(
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(5.dp)
                    .size(20.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(Color.White.copy(alpha = 0.9f)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    Icons.Default.PlayArrow,
                    contentDescription = null,
                    tint = Color(0xFF0B0D13),
                    modifier = Modifier.size(12.dp),
                )
            }
        }
        Spacer(Modifier.width(Space.md))
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = row.title,
                    style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                    color = colors.textPrimary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (newEpisodes > 0) {
                    Spacer(Modifier.width(5.dp))
                    UpdateCountBadge(count = newEpisodes, compact = true, text = "更新 +$newEpisodes")
                }
            }
            Spacer(Modifier.height(3.dp))
            Text(
                text = buildString {
                    row.episodeName?.takeIf { it.isNotBlank() }?.let { append(it) }
                    if (row.durationMs > 0) {
                        if (isNotEmpty()) append(" · ")
                        append(formatDuration(row.positionMs))
                        append(" / ")
                        append(formatDuration(row.durationMs))
                    }
                },
                style = MaterialTheme.typography.labelSmall,
                color = colors.textSecondary,
                maxLines = 1,
            )
            Spacer(Modifier.height(7.dp))
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(3.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(colors.hairlineStrong),
            ) {
                if (fraction > 0f) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(fraction)
                            .height(3.dp)
                            .background(colors.brand),
                    )
                }
            }
        }
        Spacer(Modifier.width(Space.sm))
        Column(horizontalAlignment = Alignment.End) {
            Text(
                text = "${(fraction * 100).toInt()}%",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold,
                ),
                color = colors.brandSecondary,
            )
            Text(
                text = "续播",
                style = MaterialTheme.typography.labelSmall,
                color = colors.brand,
            )
        }
        IconButton(onClick = onRemove) {
            Icon(
                Icons.Default.DeleteOutline,
                contentDescription = "删除记录",
                tint = colors.textTertiary,
                modifier = Modifier.size(17.dp),
            )
        }
    }
}

private fun formatDuration(ms: Long): String {
    val total = (ms / 1000).coerceAtLeast(0)
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%02d:%02d".format(m, s)
}
