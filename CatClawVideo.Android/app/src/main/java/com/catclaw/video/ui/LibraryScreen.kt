package com.catclaw.video.ui

import android.os.Build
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
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.History
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Pets
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Storage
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
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.BuildConfig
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
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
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
    onGoHome: () -> Unit,
    onSearchTitle: (String) -> Unit,
) {
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()

    var tab by remember { mutableIntStateOf(0) }
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var favorites by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var confirmClear by remember { mutableStateOf(false) }
    var showAbout by remember { mutableStateOf(false) }
    var doubanHot by remember { mutableStateOf<List<com.catclaw.video.data.douban.DoubanApi.HotVideo>>(emptyList()) }
    var doubanLoading by remember { mutableStateOf(true) }

    LaunchedEffect(Unit) {
        doubanLoading = true
        doubanHot = com.catclaw.video.data.douban.DoubanApi.yearlyHot()
        doubanLoading = false
    }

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
                    subtitle = "LIBRARY & ACCOUNT",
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
                reload()
                snackbar.show("已删除这条观看记录")
            }
        }

        if (landscape) {
            // 横屏：左侧账号与入口固定，右侧独立滚动观看记录/收藏
            Row(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(start = Space.screenH, end = Space.screenH, top = Space.xs),
                horizontalArrangement = Arrangement.spacedBy(Space.lg),
            ) {
                LazyColumn(
                    modifier = Modifier.width(360.dp).fillMaxHeight(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    item(key = "header") {
                        LibraryHeader(
                            device = "${Build.MODEL} · Android ${Build.VERSION.RELEASE}",
                            sourceName = currentSite?.name ?: "未配置",
                            favoriteCount = favorites.size,
                            historyCount = history.size,
                            siteCount = sites.count { it.playable },
                            onOpenSources = onOpenSources,
                            onOpenSettings = onOpenSettings,
                            onClearHistory = {
                                if (history.isEmpty()) snackbar.show("暂无观看记录") else confirmClear = true
                            },
                            onAbout = { showAbout = true },
                        )
                    }
                }
                LazyColumn(
                    modifier = Modifier.weight(1f).fillMaxHeight(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    item(key = "douban") {
                        DoubanHotSection(
                            videos = doubanHot,
                            loading = doubanLoading,
                            onPick = onSearchTitle,
                        )
                    }
                    libraryBodyItems(
                        tab = tab,
                        onTab = { tab = it },
                        loaded = loaded,
                        history = history,
                        favorites = favorites,
                        favoriteColumns = 4,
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
                        device = "${Build.MODEL} · Android ${Build.VERSION.RELEASE}",
                        sourceName = currentSite?.name ?: "未配置",
                        favoriteCount = favorites.size,
                        historyCount = history.size,
                        siteCount = sites.count { it.playable },
                        onOpenSources = onOpenSources,
                        onOpenSettings = onOpenSettings,
                        onClearHistory = {
                            if (history.isEmpty()) snackbar.show("暂无观看记录") else confirmClear = true
                        },
                        onAbout = { showAbout = true },
                    )
                }
                item(key = "douban") {
                    DoubanHotSection(
                        videos = doubanHot,
                        loading = doubanLoading,
                        onPick = onSearchTitle,
                    )
                }
                libraryBodyItems(
                    tab = tab,
                    onTab = { tab = it },
                    loaded = loaded,
                    history = history,
                    favorites = favorites,
                    favoriteColumns = 3,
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
                    reload()
                    snackbar.show("观看记录已清空")
                }
            },
            onDismiss = { confirmClear = false },
        )
    }

    if (showAbout) {
        AlertDialog(
            onDismissRequest = { showAbout = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            textContentColor = CatClaw.colors.textSecondary,
            title = {
                Text("猫爪影视", style = MaterialTheme.typography.titleMedium)
            },
            text = {
                Text(
                    text = "CatClawVideo · 原生安卓客户端\n" +
                        "版本 v${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE})\n" +
                        "包名 com.catclaw.video.kt\n\n" +
                        "MIT License · 仅提供播放器与片源解析能力，不内置任何片源。",
                    style = MaterialTheme.typography.bodySmall,
                    color = CatClaw.colors.textSecondary,
                )
            },
            confirmButton = {
                PrimaryButton(text = "知道了", onClick = { showAbout = false })
            },
        )
    }
}

@Composable
private fun LibraryHeader(
    device: String,
    sourceName: String,
    favoriteCount: Int,
    historyCount: Int,
    siteCount: Int,
    onOpenSources: () -> Unit,
    onOpenSettings: () -> Unit,
    onClearHistory: () -> Unit,
    onAbout: () -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Space.sm)) {
        ProfileCard(
            device = device,
            sourceName = sourceName,
            onSettings = onOpenSettings,
        )
        Row(
            modifier = Modifier.fillMaxWidth().padding(top = Space.xs),
            horizontalArrangement = Arrangement.spacedBy(Space.sm),
        ) {
            StatBox("$favoriteCount", "收藏", Modifier.weight(1f))
            StatBox("$historyCount", "观看记录", Modifier.weight(1f))
            StatBox("$siteCount", "可用站点", Modifier.weight(1f))
        }
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(Space.sm),
        ) {
            QuickAction(Icons.Default.Storage, "源配置", onOpenSources, Modifier.weight(1f))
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
    favoriteColumns: Int,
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
        } else {
            items(history, key = { "${it.sourceKey}#${it.itemId}" }) { row ->
                HistoryRowCard(
                    row = row,
                    onClick = { onOpenRow(row) },
                    onRemove = { onRemoveRow(row) },
                )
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
                                PosterCard(
                                    item = VodItem(
                                        id = row.itemId,
                                        sourceKey = row.sourceKey,
                                        title = row.title,
                                        cover = row.cover,
                                    ),
                                    onClick = { onOpenRow(row) },
                                    modifier = Modifier.weight(1f),
                                )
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
private fun ProfileCard(
    device: String,
    sourceName: String,
    onSettings: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(18.dp))
            .background(
                Brush.linearGradient(
                    listOf(colors.surfaceElevated, colors.surface),
                )
            )
            .border(1.dp, colors.hairline, RoundedCornerShape(18.dp))
            .padding(14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(50.dp)
                .clip(RoundedCornerShape(16.dp))
                .background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand))),
            contentAlignment = Alignment.Center,
        ) {
            Icon(Icons.Default.Pets, contentDescription = null, tint = colors.onBrand, modifier = Modifier.size(26.dp))
        }
        Spacer(Modifier.width(Space.md))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = "猫爪用户",
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
                color = colors.textPrimary,
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(4.dp)
                        .clip(RoundedCornerShape(Radius.pill))
                        .background(colors.success),
                )
                Spacer(Modifier.width(5.dp))
                Text(
                    text = device,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Text(
                text = "当前源：$sourceName",
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        IconButton(onClick = onSettings) {
            Icon(Icons.Default.Settings, contentDescription = "设置", tint = colors.textSecondary)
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
        Text(text = label, style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
    }
}

@Composable
private fun HistoryRowCard(
    row: VideoDatabase.HistoryRow,
    onClick: () -> Unit,
    onRemove: () -> Unit,
) {
    val colors = CatClaw.colors
    val fraction = if (row.durationMs > 0) {
        (row.positionMs.toFloat() / row.durationMs).coerceIn(0f, 1f)
    } else {
        0f
    }
    Row(
        modifier = Modifier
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
            Text(
                text = row.title,
                style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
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
                    .background(Color.White.copy(alpha = 0.1f)),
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

/**
 * 豆瓣年度热门（移植 TVBox UserFragment 的「年度热门」）。
 *
 * <p>海报来自豆瓣公开接口；点击不是直接播放，而是带着片名跳到搜索页，
 * 到本地订阅里找真正能播的源——和 TVBox 的行为一致。</p>
 */
@Composable
internal fun DoubanHotSection(
    videos: List<com.catclaw.video.data.douban.DoubanApi.HotVideo>,
    loading: Boolean,
    onPick: (String) -> Unit,
) {
    if (!loading && videos.isEmpty()) return
    val colors = CatClaw.colors
    Column(verticalArrangement = Arrangement.spacedBy(Space.sm)) {
        Row(verticalAlignment = Alignment.Bottom) {
            Text(
                text = "豆瓣年度热门",
                style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
            )
            Spacer(Modifier.width(Space.sm))
            Text(
                text = "DOUBAN",
                style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                color = colors.textTertiary,
            )
            Spacer(Modifier.weight(1f))
            if (loading) {
                Text(
                    text = "加载中…",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        // 豆瓣接口偶发重复条目；url/标题当 Lazy key，重复会直接崩进程
        val uniqueVideos = videos.distinctBy { it.url.ifBlank { it.title } }
        LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
            if (uniqueVideos.isEmpty()) {
                items(6) { index ->
                    Box(
                        modifier = Modifier
                            .width(112.dp)
                            .aspectRatio(Sizes.posterAspect)
                            .clip(CatClawShape.card)
                            .background(colors.surface),
                    )
                }
            } else {
                items(uniqueVideos, key = { it.url.ifBlank { it.title } }) { video ->
                    PosterCard(
                        item = VodItem(
                            id = video.url.ifBlank { video.title },
                            sourceKey = "douban",
                            title = video.title,
                            cover = video.cover,
                            score = video.rate.toDoubleOrNull() ?: 0.0,
                        ),
                        onClick = { onPick(video.title) },
                        modifier = Modifier.width(112.dp),
                    )
                }
            }
        }
    }
}
