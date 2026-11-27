package com.catclaw.video.ui.components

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
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed as listItemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 底部弹层的公共外壳参数：统一圆角、统一把手、统一底色。
 * 各页面不要再直接调 [ModalBottomSheet]，保持弹层观感一致。
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun CatClawSheet(
    onDismiss: () -> Unit,
    content: @Composable () -> Unit,
) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = CatClaw.colors.surface,
        contentColor = CatClaw.colors.textPrimary,
        scrimColor = CatClaw.colors.scrim.copy(alpha = 0.55f),
        dragHandle = { CatClawSheetHandle() },
    ) {
        content()
    }
}

/**
 * 站点选择弹层。
 *
 * <p>为什么用弹层而不是一排芯片：真实订阅有 100+ 个站点，芯片行会滑不到头。
 * 弹层里带搜索框 + 可用性标记，选完立即回到原页面（不跳页）。</p>
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SitePickerSheet(
    sites: List<VodSite>,
    currentKey: String?,
    onPick: (VodSite) -> Unit,
    onDismiss: () -> Unit,
) {
    var query by remember { mutableStateOf("") }
    val filtered = remember(sites, query) {
        val kw = query.trim()
        if (kw.isEmpty()) sites else sites.filter { it.name.contains(kw, ignoreCase = true) }
    }

    CatClawSheet(onDismiss = onDismiss) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .fillMaxHeight(0.82f)
                .padding(horizontal = Space.screenH),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = "切换片源",
                    style = MaterialTheme.typography.titleMedium,
                    color = CatClaw.colors.textPrimary,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    text = "${sites.count { it.playable }}/${sites.size} 可用",
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                )
            }
            Spacer(Modifier.height(Space.md))
            SearchField(
                value = query,
                onValueChange = { query = it },
                onSearch = {},
                placeholder = "搜索站点名",
            )
            Spacer(Modifier.height(Space.sm))
            if (filtered.isEmpty()) {
                EmptyState(
                    icon = Icons.Default.Check,
                    title = "没有匹配的站点",
                    description = "试试更短的关键词",
                    compact = true,
                )
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                ) {
                    items(filtered, key = { it.key }) { site ->
                        SitePickerRow(
                            site = site,
                            selected = site.key == currentKey,
                            onClick = { onPick(site) },
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SitePickerRow(site: VodSite, selected: Boolean, onClick: () -> Unit) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .clickable(enabled = site.playable, onClick = onClick)
            .padding(horizontal = Space.md, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = site.name,
                style = MaterialTheme.typography.bodyMedium,
                color = if (site.playable) colors.textPrimary else colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = site.statusNote ?: typeLabel(site),
                style = MaterialTheme.typography.labelSmall,
                color = if (site.playable) colors.textTertiary else colors.warning,
                maxLines = 1,
            )
        }
        if (selected) {
            Icon(
                Icons.Default.Check,
                contentDescription = "当前",
                tint = colors.brand,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}

internal fun typeLabel(site: VodSite): String = when {
    site.spiderKind == SpiderKind.JAR -> "jar 爬虫"
    site.spiderKind == SpiderKind.SCRIPT -> "脚本源"
    site.type == 0 -> "MacCMS XML"
    site.type == 1 -> "MacCMS JSON"
    else -> "type ${site.type}"
}

/**
 * 选集弹层：线路芯片 + 剧集网格。
 *
 * <p>播放页原来只有一个「下一集」按钮，长剧集（100+）无法跳转。这里把线路与剧集
 * 合成一个弹层：换线不需要退出播放页，选中的集立即开播。</p>
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun EpisodePickerSheet(
    sources: List<VodPlaySource>,
    sourceIndex: Int,
    episodeIndex: Int,
    onPick: (sourceIndex: Int, episodeIndex: Int) -> Unit,
    onDismiss: () -> Unit,
) {
    var currentSource by remember { mutableIntStateOf(sourceIndex.coerceAtLeast(0)) }
    val episodes = sources.getOrNull(currentSource)?.episodes.orEmpty()

    // 弹层高度跟着内容走：只有 1 集时不该占满 82% 屏幕（那会像加载失败）。
    // 按「每行 4 格」估算行数，再被屏幕高度的 82% 截断。
    val rows = ((episodes.size + 3) / 4).coerceAtLeast(1)
    val estimated = (132 + rows * 48).dp
    val maxHeight = (androidx.compose.ui.platform.LocalConfiguration.current.screenHeightDp * 0.82f).dp
    val sheetHeight = if (estimated < maxHeight) estimated else maxHeight

    CatClawSheet(onDismiss = onDismiss) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .height(sheetHeight)
                .padding(horizontal = Space.screenH),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = "选集",
                    style = MaterialTheme.typography.titleMedium,
                    color = CatClaw.colors.textPrimary,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    text = "第 ${currentSource + 1}/${sources.size} 条线路",
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                )
            }
            if (sources.size > 1) {
                Spacer(Modifier.height(Space.sm))
                LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                    listItemsIndexed(sources) { index, source ->
                        CatClawChip(
                            text = source.name,
                            selected = index == currentSource,
                            onClick = { currentSource = index },
                        )
                    }
                }
            }
            Spacer(Modifier.height(Space.md))
            if (episodes.isEmpty()) {
                EmptyState(icon = Icons.Default.Check, title = "这条线路没有剧集", compact = true)
            } else {
                LazyVerticalGrid(
                    columns = GridCells.Adaptive(minSize = 76.dp),
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(bottom = Space.xl),
                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                    verticalArrangement = Arrangement.spacedBy(Space.sm),
                ) {
                    itemsIndexed(episodes) { index, episode ->
                        val active = currentSource == sourceIndex && index == episodeIndex
                        Box(
                            modifier = Modifier
                                .height(40.dp)
                                .clip(RoundedCornerShape(Radius.sm))
                                .background(if (active) CatClaw.colors.brandSoft else CatClaw.colors.surfaceElevated)
                                .border(
                                    1.dp,
                                    if (active) CatClaw.colors.brand else CatClaw.colors.hairline,
                                    RoundedCornerShape(Radius.sm),
                                )
                                .clickable { onPick(currentSource, index) },
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = episodeLabel(episode.name, index),
                                style = MaterialTheme.typography.labelMedium,
                                color = if (active) CatClaw.colors.brand else CatClaw.colors.textSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(horizontal = Space.xs),
                            )
                        }
                    }
                }
            }
        }
    }
}

/** 剧集横条（详情页顶部「看到第几集」提示用）。 */
@Composable
fun EpisodeProgressHint(text: String, modifier: Modifier = Modifier) {
    Row(
        modifier = modifier
            .clip(RoundedCornerShape(Radius.sm))
            .background(CatClaw.colors.brandSoft)
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .width(3.dp)
                .height(14.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(CatClaw.colors.brand),
        )
        Spacer(Modifier.width(Space.sm))
        Text(
            text = text,
            style = MaterialTheme.typography.labelMedium,
            color = CatClaw.colors.brand,
        )
    }
}