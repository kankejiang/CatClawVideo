package com.catclaw.video.ui.components

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.focusable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed as listItemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodFilterGroup
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.subscription.TvBoxConfigParser
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.delay

/**
 * 底部弹层的公共外壳参数：统一圆角、统一把手、统一底色。
 * 各页面不要再直接调 ModalBottomSheet；这里改用 Dialog 承载，保证 Android TV 遥控器
 * 的焦点能真正进入弹层（Material3 ModalBottomSheet 在电视上初始焦点不可靠）。
 */
@Composable
internal fun CatClawSheet(
    onDismiss: () -> Unit,
    contentFocus: FocusRequester? = null,
    content: @Composable () -> Unit,
) {
    val closeFocus = remember { FocusRequester() }
    LaunchedEffect(contentFocus) {
        delay(220)
        runCatching { (contentFocus ?: closeFocus).requestFocus() }
    }
    BackHandler(onBack = onDismiss)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(CatClaw.colors.scrim.copy(alpha = 0.55f))
            .pointerInput(Unit) {
                detectTapGestures { onDismiss() }
            },
    ) {
        Surface(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .windowInsetsPadding(
                    WindowInsets.safeDrawing.only(
                        WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom
                    )
                ),
            shape = RoundedCornerShape(topStart = 22.dp, topEnd = 22.dp),
            color = CatClaw.colors.surface,
        ) {
            Column(
                modifier = Modifier.fillMaxWidth(),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(start = Space.xs, end = Space.xs),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Box(modifier = Modifier.weight(1f)) {
                        CatClawSheetHandle()
                    }
                    Box(
                        modifier = Modifier
                            .focusRequester(closeFocus)
                            .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
                            .clickableNoRipple(onDismiss)
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                    ) {
                        Text("关闭", color = CatClaw.colors.brand)
                    }
                }
                content()
            }
        }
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
    switchingKey: String? = null,
    onPick: (VodSite) -> Unit,
    onManageSources: (() -> Unit)? = null,
    onDismiss: () -> Unit,
) {
    var query by remember { mutableStateOf("") }
    val busy = switchingKey != null
    val switchingName = sites.firstOrNull { it.key == switchingKey }?.name
    val firstFocus = remember { FocusRequester() }
    val filtered = remember(sites, query) {
        val kw = query.trim()
        if (kw.isEmpty()) sites else sites.filter { it.name.contains(kw, ignoreCase = true) }
    }
    // 手机横屏 360~410dp、电视盒子横屏约 590dp，都算「矮屏」：站点弹层顶满高度、
    // 压缩标题/搜索区间距，否则去掉系统栏与弹层头部后列表只剩三四行。
    // 竖屏手机/平板也顺带受益，能一屏看到更多站点。
    val screenHeightDp = androidx.compose.ui.platform.LocalConfiguration.current.screenHeightDp
    val compactHeight = screenHeightDp < 700
    val sheetHeightFraction = if (compactHeight) 0.96f else 0.90f
    // 打开时直接停在当前勾选的站点，而不是又从第 1 行开始翻。
    // 搜索后当前站点可能被过滤掉，此时回到结果顶部；清空搜索再回到当前站点。
    val listState = rememberLazyListState(
        initialFirstVisibleItemIndex = sitePickerInitialIndex(filtered, currentKey),
    )
    LaunchedEffect(query, sites, currentKey) {
        listState.scrollToItem(sitePickerInitialIndex(filtered, currentKey))
    }

    CatClawSheet(onDismiss = onDismiss, contentFocus = firstFocus) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .fillMaxHeight(sheetHeightFraction)
                .padding(horizontal = Space.screenH),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                // 标题即入口：点「切换片源」收起本站点列表，去源配置页管理/切换订阅片源。
                if (onManageSources != null) {
                    CatClawChip(
                        text = "切换片源",
                        selected = false,
                        onClick = onManageSources,
                        leadingIcon = Icons.Default.SwapHoriz,
                        enabled = !busy,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    Spacer(Modifier.weight(1f))
                } else {
                    Text(
                        text = "切换片源",
                        style = MaterialTheme.typography.titleMedium,
                        color = CatClaw.colors.textPrimary,
                        modifier = Modifier.weight(1f),
                    )
                }
                Text(
                    text = "${sites.count { it.playable }}/${sites.size} 可用",
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                )
            }
            Spacer(Modifier.height(if (compactHeight) Space.xs else Space.md))
            SearchField(
                value = query,
                onValueChange = { query = it },
                onSearch = {},
                placeholder = "搜索站点名",
                focusRequester = firstFocus,
            )
            Spacer(Modifier.height(if (compactHeight) Space.xs else Space.sm))
            if (busy) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(bottom = if (compactHeight) 2.dp else Space.sm),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(16.dp),
                        strokeWidth = 2.dp,
                        color = CatClaw.colors.brand,
                    )
                    Spacer(Modifier.width(Space.sm))
                    Text(
                        text = "正在加载 ${switchingName ?: "站点"}…",
                        style = MaterialTheme.typography.labelMedium,
                        color = CatClaw.colors.textSecondary,
                    )
                }
            }
            if (filtered.isEmpty()) {
                EmptyState(
                    icon = Icons.Default.Check,
                    title = "没有匹配的站点",
                    description = "试试更短的关键词",
                    compact = true,
                )
            } else {
                LazyColumn(
                    state = listState,
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(bottom = Space.lg),
                    verticalArrangement = Arrangement.spacedBy(1.dp),
                ) {
                    // 下标参与 key：即使上游数据（旧缓存/自定义订阅）仍有重复 key，
                    // 滚动到第二条时也不会触发 Compose「Key was already used」闪退。
                    listItemsIndexed(filtered, key = { index, site -> "$index:${site.key}" }) { _, site ->
                        SitePickerRow(
                            site = site,
                            selected = site.key == currentKey,
                            switching = site.key == switchingKey,
                            enabled = !busy,
                            onClick = { onPick(site) },
                        )
                    }
                }
            }
        }
    }
}

/**
 * 站点选择列表首次打开时的落点：当前选中站点在过滤后列表中的下标。
 *
 * <p>独立成纯函数，避免「当前站点不在结果里 / 还没选中站点」时误用 -1；
 * 这两种情况都从第 0 行开始。</p>
 */
internal fun sitePickerInitialIndex(sites: List<VodSite>, currentKey: String?): Int {
    if (currentKey.isNullOrBlank()) return 0
    return sites.indexOfFirst { it.key == currentKey }.coerceAtLeast(0)
}

@Composable
private fun SitePickerRow(
    site: VodSite,
    selected: Boolean,
    switching: Boolean = false,
    enabled: Boolean = true,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(CatClawShape.card)
            .focusRing(CatClawShape.card, scaleOnFocus = false)
            .clickable(enabled = enabled && site.playable, onClick = onClick)
            .padding(horizontal = Space.md, vertical = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = site.name,
                style = MaterialTheme.typography.bodyMedium.copy(lineHeight = 17.sp),
                color = if (site.playable) colors.textPrimary else colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Text(
                text = site.statusNote ?: typeLabel(site),
                style = MaterialTheme.typography.labelSmall.copy(lineHeight = 12.sp),
                color = if (site.playable) colors.textTertiary else colors.warning,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (switching) {
            CircularProgressIndicator(
                modifier = Modifier.size(18.dp),
                strokeWidth = 2.dp,
                color = colors.brand,
            )
        } else if (selected) {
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
    site.spiderKind == SpiderKind.PYTHON -> "python 源"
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
    val firstFocus = remember { FocusRequester() }
    val episodes = sources.getOrNull(currentSource)?.episodes.orEmpty()

    // 弹层高度跟着内容走：只有 1 集时不该占满 82% 屏幕（那会像加载失败）。
    // 按「每行 4 格」估算行数，再被屏幕高度的 82% 截断。
    val rows = ((episodes.size + 3) / 4).coerceAtLeast(1)
    val estimated = (132 + rows * 48).dp
    val maxHeight = (androidx.compose.ui.platform.LocalConfiguration.current.screenHeightDp * 0.82f).dp
    val sheetHeight = if (estimated < maxHeight) estimated else maxHeight

    CatClawSheet(onDismiss = onDismiss, contentFocus = firstFocus) {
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
                                .focusRing(RoundedCornerShape(Radius.sm))
                                .then(
                                    if (index == 0) Modifier.focusRequester(firstFocus) else Modifier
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

/**
 * 分类筛选器（对应 TVBox `GridFilterDialog`）。
 *
 * <p>分组内单选：再点一次已选项 = 取消（等同「全部」）。应用时只把有值的项交给仓库，
 * 空值不写进 filter map —— TVBox 的 `extend` 也是这个语义。</p>
 *
 * <p>为什么用底部弹层而不是对话框：筛选器通常 3-5 组、每组 10+ 选项，
 * 对话框在手机上会顶到键盘区且滚动体验差。</p>
 */
@OptIn(ExperimentalMaterial3Api::class, androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
fun FilterSheet(
    categoryName: String,
    groups: List<VodFilterGroup>,
    initial: Map<String, String>,
    onApply: (Map<String, String>) -> Unit,
    onDismiss: () -> Unit,
) {
    val selected = remember(groups) {
        androidx.compose.runtime.mutableStateMapOf<String, String>().apply { putAll(initial) }
    }
    val firstFocus = remember { FocusRequester() }
    val maxHeight = (androidx.compose.ui.platform.LocalConfiguration.current.screenHeightDp * 0.78f).dp

    CatClawSheet(onDismiss = onDismiss, contentFocus = firstFocus) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(max = maxHeight)
                .padding(horizontal = Space.screenH),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "筛选",
                        style = MaterialTheme.typography.titleMedium,
                        color = CatClaw.colors.textPrimary,
                    )
                    Text(
                        text = categoryName,
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
                if (selected.isNotEmpty()) {
                    GhostButton(text = "重置", onClick = { selected.clear() })
                }
            }
            Spacer(Modifier.height(Space.sm))
            if (groups.isEmpty()) {
                Column(
                    modifier = Modifier
                        .weight(1f, fill = false)
                        .padding(vertical = Space.lg),
                ) {
                    Text(
                        text = "当前站点/分类没有提供筛选参数",
                        style = MaterialTheme.typography.bodyMedium,
                        color = CatClaw.colors.textSecondary,
                    )
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "筛选项由订阅和站点返回；可以在「切换站点」里换一个提供筛选的源。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            } else {
                LazyColumn(
                    modifier = Modifier.weight(1f, fill = false),
                    contentPadding = PaddingValues(bottom = Space.md),
                    verticalArrangement = Arrangement.spacedBy(Space.lg),
                ) {
                    items(groups, key = { it.key }) { group ->
                        Column {
                            Text(
                                text = group.name,
                                style = MaterialTheme.typography.labelMedium,
                                color = CatClaw.colors.textSecondary,
                            )
                            Spacer(Modifier.height(Space.sm))
                            androidx.compose.foundation.layout.FlowRow(
                                horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                verticalArrangement = Arrangement.spacedBy(Space.sm),
                            ) {
                                group.values.forEach { value ->
                                    val active = selected[group.key] == value.param
                                    CatClawChip(
                                        text = value.display.ifBlank { "全部" },
                                        selected = active,
                                        onClick = {
                                            if (active) selected.remove(group.key)
                                            else selected[group.key] = value.param
                                        },
                                        modifier = if (
                                            group === groups.firstOrNull() &&
                                            value === group.values.firstOrNull()
                                        ) {
                                            Modifier.focusRequester(firstFocus)
                                        } else {
                                            Modifier
                                        },
                                    )
                                }
                            }
                        }
                    }
                }
            }
            Spacer(Modifier.height(Space.sm))
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(bottom = Space.lg),
                horizontalArrangement = Arrangement.spacedBy(Space.sm),
            ) {
                PrimaryButton(
                    text = "确定",
                    onClick = {
                        onApply(
                            selected.filterValues { it.isNotBlank() }
                        )
                    },
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }
}

/**
 * 多仓线路选择（对应 TVBox `ApiDialog` 的选线页）。
 *
 * <p>订阅顶层只有 `urls` 时必须先选一条线才能拿到真配置；原实现固定取第 0 条，
 * 用户既不知道有多条，也没法换。</p>
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LinePickerSheet(
    lines: List<TvBoxConfigParser.SubscriptionLine>,
    onPick: (Int) -> Unit,
    onDismiss: () -> Unit,
) {
    val rowHeight = 56
    val firstFocus = remember { FocusRequester() }
    val estimated = (128 + lines.size * rowHeight).dp
    val maxHeight = (androidx.compose.ui.platform.LocalConfiguration.current.screenHeightDp * 0.82f).dp
    val sheetHeight = if (estimated < maxHeight) estimated else maxHeight

    CatClawSheet(onDismiss = onDismiss, contentFocus = firstFocus) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .height(sheetHeight)
                .padding(horizontal = Space.screenH),
        ) {
            Text(
                text = "选择线路",
                style = MaterialTheme.typography.titleMedium,
                color = CatClaw.colors.textPrimary,
            )
            Text(
                text = "这是多仓订阅，共 ${lines.size} 条线路",
                style = MaterialTheme.typography.labelSmall,
                color = CatClaw.colors.textTertiary,
            )
            Spacer(Modifier.height(Space.sm))
            LazyColumn(modifier = Modifier.fillMaxSize()) {
                listItemsIndexed(lines) { index, line ->
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(CatClawShape.card)
                            .focusRing(CatClawShape.card, scaleOnFocus = false)
                            .then(
                                if (index == 0) Modifier.focusRequester(firstFocus) else Modifier
                            )
                            .clickable { onPick(index) }
                            .padding(horizontal = Space.md, vertical = Space.md),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Box(
                            modifier = Modifier
                                .size(24.dp)
                                .clip(RoundedCornerShape(Radius.xs))
                                .background(CatClaw.colors.surfaceElevated),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = "${index + 1}",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        Spacer(Modifier.width(Space.md))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = line.name,
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            Text(
                                text = line.url.substringAfter("://").take(48),
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textTertiary,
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
