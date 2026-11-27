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
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material.icons.filled.History
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.components.CatClawConfirmDialog
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawSegmentedTabs
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.ListSkeleton
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.PosterThumb
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 「我的」：继续观看 + 收藏。
 *
 * <p>两件事在影视壳里观看路径几乎一样（点进去继续播），所以合成一个双标签页；
 * 标签用分段控件而不是 TabRow —— 只有两项时 TabRow 的等分横条显得空。</p>
 *
 * <p>删除策略：单条删除即时生效 + Snackbar 提示（可重新收藏/重看），
 * 清空全部走确认弹窗 —— 这是唯一不可逆的批量操作。</p>
 */
@Composable
fun LibraryScreen(
    container: AppContainer,
    bottomBar: @Composable () -> Unit,
    onOpenItem: (VodItem) -> Unit,
    onGoHome: () -> Unit,
) {
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()

    var tab by remember { mutableIntStateOf(0) }
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var favorites by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var confirmClear by remember { mutableStateOf(false) }

    suspend fun reload() {
        withContext(Dispatchers.IO) {
            runCatching { container.db.listHistory(200) }.getOrDefault(emptyList())
        }.let { history = it }
        withContext(Dispatchers.IO) {
            runCatching { container.db.listFavorites() }.getOrDefault(emptyList())
        }.let { favorites = it }
        loaded = true
    }

    var tick by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { tick++ }
    LaunchedEffect(tick) { reload() }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "我的",
                subtitle = "共 ${history.size} 条观看记录 · ${favorites.size} 个收藏",
                actions = {
                    if (tab == 0 && history.isNotEmpty()) {
                        GhostButton(text = "清空", onClick = { confirmClear = true })
                    }
                },
            )
        },
        bottomBar = bottomBar,
    ) {
        Column(modifier = Modifier.fillMaxSize()) {
            CatClawSegmentedTabs(
                tabs = listOf("继续观看 (${history.size})", "收藏 (${favorites.size})"),
                selectedIndex = tab,
                onSelect = { tab = it },
                modifier = Modifier.padding(horizontal = Space.screenH),
            )
            Spacer(Modifier.height(Space.sm))

            val rows = if (tab == 0) history else favorites
            when {
                !loaded -> {
                    ListSkeleton(rows = 6, modifier = Modifier.padding(Space.screenH))
                }
                rows.isEmpty() -> {
                    if (tab == 0) {
                        EmptyState(
                            icon = Icons.Default.History,
                            title = "还没有观看记录",
                            description = "看过的影片会出现在这里，方便接着看",
                            actionText = "去找片",
                            onAction = onGoHome,
                        )
                    } else {
                        EmptyState(
                            icon = Icons.Default.FavoriteBorder,
                            title = "还没有收藏",
                            description = "在详情页点收藏，之后可以在这里找到",
                            actionText = "去找片",
                            onAction = onGoHome,
                        )
                    }
                }
                else -> {
                    LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(
                            start = Space.screenH,
                            end = Space.screenH,
                            top = Space.xs,
                            bottom = Space.xl,
                        ),
                        verticalArrangement = Arrangement.spacedBy(Space.sm),
                    ) {
                        items(rows, key = { "${it.sourceKey}#${it.itemId}" }) { row ->
                            LibraryRow(
                                row = row,
                                showProgress = tab == 0,
                                onClick = {
                                    onOpenItem(
                                        VodItem(
                                            id = row.itemId,
                                            sourceKey = row.sourceKey,
                                            title = row.title,
                                            cover = row.cover,
                                        )
                                    )
                                },
                                onRemove = {
                                    scope.launch {
                                        withContext(Dispatchers.IO) {
                                            if (tab == 0) {
                                                container.db.deleteHistory(row.sourceKey, row.itemId)
                                            } else {
                                                container.db.removeFavorite(row.sourceKey, row.itemId)
                                            }
                                        }
                                        reload()
                                        snackbar.show(if (tab == 0) "已删除这条观看记录" else "已取消收藏")
                                    }
                                },
                                removeIcon = if (tab == 0) Icons.Default.DeleteOutline else Icons.Default.Favorite,
                            )
                        }
                    }
                }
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
}

@Composable
private fun LibraryRow(
    row: VideoDatabase.HistoryRow,
    showProgress: Boolean,
    onClick: () -> Unit,
    onRemove: () -> Unit,
    removeIcon: androidx.compose.ui.graphics.vector.ImageVector,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .background(colors.surface)
            .border(1.dp, colors.hairline, CatClawShape.card)
            .clickable(onClick = onClick)
            .padding(Space.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        PosterThumb(cover = row.cover, width = 56.dp)
        Spacer(Modifier.width(Space.md))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = row.title,
                style = MaterialTheme.typography.bodyMedium,
                color = colors.textPrimary,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            if (!row.episodeName.isNullOrBlank()) {
                Spacer(Modifier.height(2.dp))
                Text(
                    text = "看到 ${row.episodeName}",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                    maxLines = 1,
                )
            }
            if (showProgress && row.durationMs > 0) {
                Spacer(Modifier.height(6.dp))
                val fraction = (row.positionMs.toFloat() / row.durationMs).coerceIn(0f, 1f)
                LinearProgressIndicator(
                    progress = { fraction },
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(3.dp)
                        .clip(RoundedCornerShape(Radius.pill)),
                    color = colors.brand,
                    trackColor = colors.surfaceElevated,
                )
                Spacer(Modifier.height(3.dp))
                Text(
                    text = "${formatDuration(row.positionMs)} / ${formatDuration(row.durationMs)}",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        IconButton(onClick = onRemove) {
            Icon(
                imageVector = removeIcon,
                contentDescription = if (showProgress) "删除记录" else "取消收藏",
                tint = if (showProgress) colors.textTertiary else colors.favorite,
                modifier = Modifier.size(18.dp),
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
