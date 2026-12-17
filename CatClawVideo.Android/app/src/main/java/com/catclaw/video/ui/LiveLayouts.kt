package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.DateRange
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.SecondaryButton
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import kotlinx.coroutines.delay

/**
 * 直播页改版 · 两套自适应布局。
 *
 * <p>同一份状态（[LiveUiModel] + [LiveUiActions]）分别渲染成：</p>
 * <ul>
 *   <li>竖屏手机 / 竖屏平板：单列滚动 + 直播舞台 + 双列/多列频道卡；</li>
 *   <li>电视 / 宽横屏：左频道栏 + 中直播舞台 + 右今日节目单。</li>
 * </ul>
 * 形态选择见 [liveLayoutMode]；具体列宽、舞台高度都从 BoxWithConstraints 的实时
 * 可用尺寸算，避免在 720p / 1080p / 4K / 20:9 手机横屏上出现写死尺寸的溢出。
 */

/* ---------------------------------------------------------------------------
 * 状态与回调
 * ------------------------------------------------------------------------- */

internal data class LiveUiModel(
    val urls: List<String>,
    val currentUrl: String?,
    val mergeAll: Boolean,
    val channels: List<LiveChannel>,
    val visibleChannels: List<LiveChannel>,
    val groups: List<String>,
    val selectedGroup: String?,
    val selectedChannel: LiveChannel?,
    val selectedNumber: Int,
    val favorites: Set<String>,
    val favoritesOnly: Boolean,
    val favoriteCount: Int,
    val query: String,
    val epg: List<EpgItem>,
    val epgLoading: Boolean,
    val canReplay: Boolean,
    val focusTick: Int = 0,
    /** 手机竖屏频道网格的恢复位置（从播放页 / 其它 Tab 返回时使用；0 = 顶部）。 */
    val initialGridIndex: Int = 0,
    val initialGridOffset: Int = 0,
)

internal class LiveUiActions(
    val selectGroup: (String?) -> Unit,
    val setQuery: (String) -> Unit,
    val toggleFavoritesOnly: () -> Unit,
    val selectChannel: (LiveChannel) -> Unit,
    val play: (LiveChannel) -> Unit,
    val toggleFavorite: (LiveChannel) -> Unit,
    val openEpg: () -> Unit,
    val openSources: () -> Unit,
    val pickSource: (String) -> Unit,
    val pickMerge: () -> Unit,
    val replay: (LiveChannel, EpgItem) -> Unit,
    val reloadEpg: () -> Unit,
    val clearFilters: () -> Unit,
    /** 手机网格滚动位置变化时上报（会话按请求键保存，返回时恢复）。 */
    val saveGridPosition: (Int, Int) -> Unit = { _, _ -> },
)

/* ---------------------------------------------------------------------------
 * 自适应入口：空态 / 加载 / 出错 / 无频道 / 手机 / 电视
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveAdaptiveContent(
    model: LiveUiModel,
    actions: LiveUiActions,
    tv: Boolean,
    landscape: Boolean,
    empty: Boolean,
    loading: Boolean,
    error: String?,
    input: String,
    sourceError: String?,
    onInputChange: (String) -> Unit,
    onSubmitInput: () -> Unit,
    onRetry: () -> Unit,
    stagePreview: LiveStagePreview? = null,
) {
    // 横屏时状态栏被隐藏（MainActivity），但导航栏 / 挖孔可能还在：只补下、左、右
    val insets = if (landscape) {
        Modifier.windowInsetsPadding(
            WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom)
        )
    } else {
        Modifier
    }
    Box(modifier = Modifier.fillMaxSize().then(insets)) {
        when {
            empty -> {
                if (tv) {
                    // 用可滚动容器：853×394 这类矮横屏手机 + 输入法弹出时也不会把内容裁掉
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .imePadding()
                            .verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.Center,
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        LiveEmptyHero(
                            tv = true,
                            input = input,
                            error = sourceError,
                            onInputChange = onInputChange,
                            onSubmit = onSubmitInput,
                            modifier = Modifier.padding(horizontal = 24.dp, vertical = 12.dp),
                        )
                    }
                } else {
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .imePadding()
                            .verticalScroll(rememberScrollState()),
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        Spacer(Modifier.height(6.dp))
                        Box(
                            modifier = Modifier
                                .widthIn(max = 500.dp)
                                .fillMaxWidth()
                                .padding(horizontal = 16.dp),
                        ) {
                            LiveEmptyHero(
                                tv = false,
                                input = input,
                                error = sourceError,
                                onInputChange = onInputChange,
                                onSubmit = onSubmitInput,
                            )
                        }
                        Spacer(Modifier.height(24.dp))
                    }
                }
            }
            loading -> LiveLoadingContent(tv = tv)
            error != null -> LiveErrorContent(
                message = error,
                tv = tv,
                onRetry = onRetry,
                onOpenSources = { actions.openSources() },
            )
            model.channels.isEmpty() -> LiveNoChannelsContent(
                tv = tv,
                onOpenSources = { actions.openSources() },
            )
            tv -> LiveTvContent(model = model, actions = actions, stagePreview = stagePreview)
            else -> LivePhoneContent(model = model, actions = actions, stagePreview = stagePreview)
        }
    }
}

/* ---------------------------------------------------------------------------
 * 竖屏：单列滚动 + 双/多列频道卡
 * ------------------------------------------------------------------------- */

@Composable
internal fun LivePhoneContent(
    model: LiveUiModel,
    actions: LiveUiActions,
    stagePreview: LiveStagePreview? = null,
) {
    BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
        // 竖屏平板也别把内容拉得太宽：限制在 ~720dp 并居中
        val sidePad = ((maxWidth - 720.dp) / 2).coerceAtLeast(16.dp)
        val usable = (maxWidth - sidePad * 2).coerceAtLeast(240.dp)
        val columns = liveGridColumns(usable.value)
        val stageHeight = (usable / 1.62f).coerceIn(170.dp, 300.dp)
        val gridState = rememberLazyGridState(
            initialFirstVisibleItemIndex = model.initialGridIndex,
            initialFirstVisibleItemScrollOffset = model.initialGridOffset,
        )
        // 把滚动位置存进直播会话：从播放页返回 / 切 Tab 回来时还在原来的位置，不会像刷新一样跳回顶部。
        LaunchedEffect(gridState) {
            snapshotFlow { gridState.firstVisibleItemIndex to gridState.firstVisibleItemScrollOffset }
                .collect { (index, offset) -> actions.saveGridPosition(index, offset) }
        }

        LazyVerticalGrid(
            columns = GridCells.Fixed(columns),
            state = gridState,
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(start = sidePad, end = sidePad, top = 2.dp, bottom = 26.dp),
            horizontalArrangement = Arrangement.spacedBy(9.dp),
            verticalArrangement = Arrangement.spacedBy(9.dp),
        ) {
            val selected = model.selectedChannel
            if (selected != null) {
                item(key = "hdr:stage", span = { GridItemSpan(maxLineSpan) }) {
                    LiveStage(
                        channel = selected,
                        channelNumber = model.selectedNumber,
                        epg = model.epg,
                        epgLoading = model.epgLoading,
                        favorite = selected.favoriteKey in model.favorites,
                        onPlay = { actions.play(selected) },
                        onToggleFavorite = { actions.toggleFavorite(selected) },
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(stageHeight),
                        preview = stagePreview,
                    )
                }
                item(key = "hdr:actions", span = { GridItemSpan(maxLineSpan) }) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(9.dp),
                    ) {
                        PrimaryButton(
                            text = "观看直播",
                            icon = Icons.Default.PlayArrow,
                            onClick = { actions.play(selected) },
                            height = 44.dp,
                            modifier = Modifier.weight(1f),
                        )
                        SecondaryButton(
                            text = "节目单",
                            icon = Icons.Default.DateRange,
                            onClick = actions.openEpg,
                            height = 44.dp,
                        )
                    }
                }
            }

            item(key = "hdr:search", span = { GridItemSpan(maxLineSpan) }) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(top = 3.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    LiveSearchField(
                        value = model.query,
                        onValueChange = actions.setQuery,
                        modifier = Modifier.weight(1f),
                    )
                    LiveFavPill(
                        selected = model.favoritesOnly,
                        count = model.favoriteCount,
                        onClick = actions.toggleFavoritesOnly,
                    )
                }
            }

            if (model.groups.size > 1) {
                item(key = "hdr:groups", span = { GridItemSpan(maxLineSpan) }) {
                    LazyRow(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(7.dp),
                    ) {
                        item(key = "group:all") {
                            LiveGroupChip(
                                text = "全部",
                                count = model.channels.size,
                                selected = model.selectedGroup == null,
                                onClick = { actions.selectGroup(null) },
                            )
                        }
                        items(model.groups, key = { "group:$it" }) { group ->
                            LiveGroupChip(
                                text = group,
                                count = model.channels.count { it.group == group },
                                selected = model.selectedGroup == group,
                                onClick = { actions.selectGroup(group) },
                            )
                        }
                    }
                }
            }

            item(key = "hdr:section", span = { GridItemSpan(maxLineSpan) }) {
                val title = when {
                    model.query.isNotBlank() -> "搜索结果"
                    model.favoritesOnly -> "我的收藏"
                    model.selectedGroup != null -> "${model.selectedGroup}频道"
                    else -> "全部频道"
                }
                val eyebrow = when {
                    model.query.isNotBlank() -> "SEARCH"
                    model.favoritesOnly -> "FAVORITES"
                    else -> "CHANNELS"
                }
                LiveSectionHeader(
                    eyebrow = eyebrow,
                    title = title,
                    count = model.visibleChannels.size,
                    modifier = Modifier.padding(top = 6.dp, bottom = 1.dp),
                )
            }

            if (model.visibleChannels.isEmpty()) {
                item(key = "hdr:empty", span = { GridItemSpan(maxLineSpan) }) {
                    LiveFilteredEmpty(
                        query = model.query,
                        favoritesOnly = model.favoritesOnly,
                        onClear = actions.clearFilters,
                    )
                }
            } else {
                items(
                    items = model.visibleChannels,
                    key = { "ch:${it.group}#${it.name}#${it.url}" },
                ) { channel ->
                    LiveChannelTile(
                        channel = channel,
                        favorite = channel.favoriteKey in model.favorites,
                        selected = channel == model.selectedChannel,
                        onClick = { actions.selectChannel(channel) },
                        onToggleFavorite = { actions.toggleFavorite(channel) },
                    )
                }
            }
        }
    }
}

/* ---------------------------------------------------------------------------
 * 电视 / 宽横屏：左频道栏 + 中舞台 + 右今日节目单
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveTvContent(
    model: LiveUiModel,
    actions: LiveUiActions,
    stagePreview: LiveStagePreview? = null,
) {
    val listState = rememberLazyListState()
    val selectedFocus = remember { FocusRequester() }

    // 进页面 / 切源 / 切分组 / 关闭弹层后：把焦点落回当前选中频道（电视遥控器不用先摸方向）
    LaunchedEffect(model.channels, model.selectedGroup, model.focusTick) {
        val idx = model.visibleChannels.indexOf(model.selectedChannel)
        if (idx >= 0) {
            runCatching { listState.scrollToItem(idx) }
            delay(140)
            runCatching { selectedFocus.requestFocus() }
        } else {
            runCatching { listState.scrollToItem(0) }
        }
    }

    BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
        // 超宽屏（例如 1080p 按 mdpi 上报的盒子）限制内容最大宽度，避免舞台被拉成一条
        val sidePad = ((maxWidth - 1432.dp) / 2).coerceAtLeast(0.dp) + 16.dp
        val contentWidth = (maxWidth - sidePad * 2).coerceAtLeast(480.dp)
        val railW = liveTvRailWidth(contentWidth.value).dp
        val epgW = liveTvEpgWidth(contentWidth.value).dp
        val compactH = maxHeight < 430.dp

        Row(
            modifier = Modifier
                .fillMaxSize()
                .padding(start = sidePad, end = sidePad, top = 10.dp, bottom = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            // ---------- 左：频道栏 ----------
            Column(modifier = Modifier.width(railW).fillMaxHeight()) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(5.dp),
                        ) {
                            LivePulseDot()
                            Text(
                                text = "LIVE CHANNELS",
                                style = MaterialTheme.typography.labelSmall.copy(
                                    fontFamily = FontFamily.Monospace,
                                    fontSize = 9.sp,
                                    letterSpacing = 1.6.sp,
                                ),
                                color = CatClaw.colors.brandSecondary,
                                maxLines = 1,
                            )
                        }
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = "${model.channels.size} 个频道 · ${model.groups.size} 个分组",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.5.sp),
                            color = CatClaw.colors.textTertiary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }

                Spacer(Modifier.height(7.dp))

                TvSourceButton(
                    label = if (model.mergeAll) "全部源 · ${model.urls.size}" else hostOf(model.currentUrl.orEmpty()).ifBlank { "未选择直播源" },
                    subtitle = if (model.mergeAll) "直播源 · 全部源合并 · 点按配置" else "直播源 · ${model.urls.size} 个源 · 点按配置",
                    onClick = actions.openSources,
                )

                Spacer(Modifier.height(7.dp))

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    LiveSearchField(
                        value = model.query,
                        onValueChange = actions.setQuery,
                        modifier = Modifier.weight(1f),
                        compact = true,
                    )
                    LiveFavPill(
                        selected = model.favoritesOnly,
                        count = model.favoriteCount,
                        onClick = actions.toggleFavoritesOnly,
                        compact = true,
                    )
                }

                if (model.groups.size > 1) {
                    Spacer(Modifier.height(7.dp))
                    LazyRow(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        item(key = "tgroup:all") {
                            LiveGroupChip(
                                text = "全部",
                                count = model.channels.size,
                                selected = model.selectedGroup == null,
                                onClick = { actions.selectGroup(null) },
                                compact = true,
                            )
                        }
                        items(model.groups, key = { "tgroup:$it" }) { group ->
                            LiveGroupChip(
                                text = group,
                                count = model.channels.count { it.group == group },
                                selected = model.selectedGroup == group,
                                onClick = { actions.selectGroup(group) },
                                compact = true,
                            )
                        }
                    }
                }

                Spacer(Modifier.height(7.dp))

                LazyColumn(
                    state = listState,
                    modifier = Modifier.weight(1f).fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(2.dp),
                    contentPadding = PaddingValues(top = 1.dp, bottom = 4.dp),
                ) {
                    if (model.visibleChannels.isEmpty()) {
                        item(key = "list-empty") {
                            LiveFilteredEmpty(
                                query = model.query,
                                favoritesOnly = model.favoritesOnly,
                                onClear = actions.clearFilters,
                            )
                        }
                    } else {
                        itemsIndexed(
                            items = model.visibleChannels,
                            key = { _, channel -> "lrow:${channel.group}#${channel.name}#${channel.url}" },
                        ) { _, channel ->
                            val selected = channel == model.selectedChannel
                            LiveChannelRow(
                                channel = channel,
                                number = model.channels.indexOf(channel) + 1,
                                favorite = channel.favoriteKey in model.favorites,
                                selected = selected,
                                onClick = { actions.selectChannel(channel) },
                                onToggleFavorite = { actions.toggleFavorite(channel) },
                                modifier = if (selected) Modifier.focusRequester(selectedFocus) else Modifier,
                            )
                        }
                    }
                }
            }

            // ---------- 中：直播舞台 ----------
            BoxWithConstraints(modifier = Modifier.weight(1f).fillMaxHeight()) {
                val selected = model.selectedChannel
                val below = if (compactH) 52.dp else 73.dp
                val stageHeight = (maxWidth * 9f / 16f)
                    .coerceIn(130.dp, 380.dp)
                    .coerceAtMost((maxHeight - below).coerceAtLeast(120.dp))

                Column(
                    modifier = Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.Center,
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    if (selected != null) {
                        LiveStage(
                            channel = selected,
                            channelNumber = model.selectedNumber,
                            epg = model.epg,
                            epgLoading = model.epgLoading,
                            favorite = selected.favoriteKey in model.favorites,
                            onPlay = { actions.play(selected) },
                            onToggleFavorite = { actions.toggleFavorite(selected) },
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(stageHeight),
                            preview = stagePreview,
                        )
                        Spacer(Modifier.height(10.dp))
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(10.dp),
                        ) {
                            PrimaryButton(
                                text = "观看直播",
                                icon = Icons.Default.PlayArrow,
                                onClick = { actions.play(selected) },
                                height = 42.dp,
                                modifier = Modifier.weight(1f),
                            )
                            SecondaryButton(
                                text = "节目单",
                                icon = Icons.Default.DateRange,
                                onClick = actions.openEpg,
                                height = 42.dp,
                            )
                        }
                        if (!compactH) {
                            Spacer(Modifier.height(8.dp))
                            Text(
                                text = "方向键选台 · 确定键确认 · 右键到舞台 / 观看直播起播",
                                style = MaterialTheme.typography.labelSmall.copy(
                                    fontFamily = FontFamily.Monospace,
                                    fontSize = 8.5.sp,
                                    letterSpacing = 0.5.sp,
                                ),
                                color = CatClaw.colors.textTertiary,
                                maxLines = 1,
                            )
                        }
                    }
                }
            }

            // ---------- 右：今日节目单 ----------
            Column(modifier = Modifier.width(epgW).fillMaxHeight()) {
                val selected = model.selectedChannel
                LiveTvEpgPanel(
                    model = model,
                    actions = actions,
                    modifier = Modifier.weight(1f).fillMaxWidth(),
                )
                if (selected != null) {
                    Spacer(Modifier.height(6.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            text = "CH ${model.selectedNumber.toString().padStart(2, '0')} · ${selected.group}",
                            style = MaterialTheme.typography.labelSmall.copy(
                                fontFamily = FontFamily.Monospace,
                                fontSize = 9.sp,
                            ),
                            color = CatClaw.colors.textTertiary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f),
                        )
                        Spacer(Modifier.width(6.dp))
                        Text(
                            text = if (model.canReplay) "支持回看" else "不支持回看",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp),
                            color = CatClaw.colors.textTertiary,
                            maxLines = 1,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun TvSourceButton(
    label: String,
    subtitle: String,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(11.dp)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(36.dp)
            .clip(shape)
            .background(colors.surface)
            .border(1.dp, colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(horizontal = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(24.dp)
                .clip(RoundedCornerShape(8.dp))
                .background(colors.brand.copy(alpha = 0.14f)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Default.Tune,
                contentDescription = null,
                tint = colors.brandSecondary,
                modifier = Modifier.size(13.dp),
            )
        }
        Spacer(Modifier.width(8.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = subtitle,
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 8.sp,
                    letterSpacing = 1.sp,
                ),
                color = colors.textTertiary,
                maxLines = 1,
            )
            Text(
                text = label,
                style = MaterialTheme.typography.labelMedium.copy(
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                ),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Spacer(Modifier.width(6.dp))
        Icon(
            imageVector = Icons.Default.ChevronRight,
            contentDescription = null,
            tint = colors.textTertiary,
            modifier = Modifier.size(14.dp),
        )
    }
}

@Composable
private fun LiveTvEpgPanel(
    model: LiveUiModel,
    actions: LiveUiActions,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(18.dp)
    val nowMs = remember(model.epg) { System.currentTimeMillis() }
    val window = remember(model.epg, nowMs) { liveEpgWindow(model.epg, nowMs) }
    val selected = model.selectedChannel

    Column(
        modifier = modifier
            .clip(shape)
            .background(
                Brush.verticalGradient(
                    listOf(colors.surfaceElevated.copy(alpha = 0.92f), colors.surface.copy(alpha = 0.92f)),
                )
            )
            .border(1.dp, colors.hairline, shape)
            .padding(start = 11.dp, end = 11.dp, top = 12.dp, bottom = 8.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.Top,
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = "PROGRAM GUIDE",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontSize = 8.5.sp,
                        letterSpacing = 1.4.sp,
                    ),
                    color = colors.brandSecondary,
                    maxLines = 1,
                )
                Spacer(Modifier.height(3.dp))
                Text(
                    text = "今日节目单",
                    style = MaterialTheme.typography.titleSmall.copy(
                        fontWeight = FontWeight.ExtraBold,
                        fontSize = 14.5.sp,
                        lineHeight = 18.sp,
                    ),
                    color = colors.textPrimary,
                    maxLines = 1,
                )
            }
            Spacer(Modifier.width(6.dp))
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(8.dp))
                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                    .clickable(onClick = actions.openEpg)
                    .padding(horizontal = 4.dp, vertical = 4.dp),
            ) {
                Text(
                    text = "全部 →",
                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.5.sp),
                    color = colors.brandSecondary,
                    maxLines = 1,
                )
            }
        }
        Spacer(Modifier.height(3.dp))
        Text(
            text = formatLiveDateTitle(0),
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontSize = 9.5.sp,
            ),
            color = colors.textTertiary,
            maxLines = 1,
        )
        Spacer(Modifier.height(6.dp))

        Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
            when {
                model.epgLoading -> Column(
                    modifier = Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.Center,
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    CircularProgressIndicator(
                        color = colors.brand,
                        strokeWidth = 2.dp,
                        modifier = Modifier.size(22.dp),
                    )
                    Spacer(Modifier.height(8.dp))
                    Text(
                        text = "节目单加载中…",
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.5.sp),
                        color = colors.textTertiary,
                    )
                }
                window.isEmpty() -> Column(
                    modifier = Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.Center,
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(
                        text = "暂无节目单",
                        style = MaterialTheme.typography.labelMedium.copy(fontSize = 11.5.sp),
                        color = colors.textTertiary,
                    )
                    Spacer(Modifier.height(6.dp))
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(8.dp))
                            .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                            .clickable(onClick = actions.reloadEpg)
                            .padding(horizontal = 8.dp, vertical = 4.dp),
                    ) {
                        Text(
                            text = "重新加载",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.5.sp),
                            color = colors.brandSecondary,
                        )
                    }
                }
                else -> LazyColumn(
                    modifier = Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.spacedBy(3.dp),
                    contentPadding = PaddingValues(bottom = 2.dp),
                ) {
                    itemsIndexed(
                        items = window,
                        key = { index, item -> "$index-${item.startMs}" },
                    ) { _, item ->
                        LiveTvEpgRow(
                            item = item,
                            nowMs = nowMs,
                            selected = selected,
                            canReplay = model.canReplay,
                            onOpenEpg = actions.openEpg,
                            onReplay = { selected?.let { actions.replay(it, item) } },
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun LiveTvEpgRow(
    item: EpgItem,
    nowMs: Long,
    selected: LiveChannel?,
    canReplay: Boolean,
    onOpenEpg: () -> Unit,
    onReplay: () -> Unit,
) {
    val colors = CatClaw.colors
    val live = item.isLive(nowMs)
    val past = item.endMs <= nowMs
    val shape = RoundedCornerShape(10.dp)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(shape)
            .then(
                if (live) {
                    Modifier.background(
                        Brush.horizontalGradient(
                            listOf(colors.brand.copy(alpha = 0.16f), colors.brand.copy(alpha = 0.03f)),
                        ),
                    )
                } else {
                    Modifier
                }
            )
            .border(
                1.dp,
                if (live) colors.brand.copy(alpha = 0.30f) else Color.Transparent,
                shape,
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onOpenEpg)
            .padding(horizontal = 7.dp, vertical = 7.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Column(modifier = Modifier.width(34.dp)) {
            Text(
                text = formatEpgTime(item.startMs),
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 9.5.sp,
                    fontWeight = FontWeight.Bold,
                ),
                color = if (live) colors.brandSecondary else colors.textSecondary,
                maxLines = 1,
            )
            Spacer(Modifier.height(1.dp))
            Text(
                text = formatEpgTime(item.endMs),
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 9.sp,
                ),
                color = colors.textTertiary,
                maxLines = 1,
            )
        }
        Spacer(Modifier.width(6.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = item.title,
                style = MaterialTheme.typography.labelSmall.copy(
                    fontSize = 11.sp,
                    lineHeight = 15.sp,
                    fontWeight = if (live) FontWeight.Bold else FontWeight.Normal,
                ),
                color = if (live) colors.textPrimary else colors.textSecondary,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            if (live) {
                Spacer(Modifier.height(4.dp))
                LiveProgressBar(progress = item.progress(nowMs), height = 2.5.dp)
            }
        }
        Spacer(Modifier.width(4.dp))
        when {
            live -> Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(5.dp))
                    .background(colors.danger)
                    .padding(horizontal = 5.dp, vertical = 2.dp),
            ) {
                Text(
                    text = "LIVE",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.ExtraBold,
                        fontSize = 7.5.sp,
                        letterSpacing = 0.5.sp,
                    ),
                    color = Color.White,
                    maxLines = 1,
                )
            }
            past && canReplay -> Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(5.dp))
                    .background(colors.brandSecondary.copy(alpha = 0.08f))
                    .border(1.dp, colors.brandSecondary.copy(alpha = 0.32f), RoundedCornerShape(5.dp))
                    .focusRing(RoundedCornerShape(5.dp), scaleOnFocus = false)
                    .clickableNoRipple(onReplay)
                    .padding(horizontal = 5.dp, vertical = 2.dp),
            ) {
                Text(
                    text = "回看",
                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 8.5.sp),
                    color = colors.brandSecondary,
                    maxLines = 1,
                )
            }
            past -> Text(
                text = "已播",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 8.sp,
                ),
                color = colors.textTertiary,
                maxLines = 1,
                modifier = Modifier.padding(top = 1.dp),
            )
        }
    }
}
