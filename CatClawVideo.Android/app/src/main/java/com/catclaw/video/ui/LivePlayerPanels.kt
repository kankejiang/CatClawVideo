package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.DateRange
import androidx.compose.material.icons.filled.GridView
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import kotlinx.coroutines.delay
import kotlin.math.roundToInt

/**
 * 新版直播播放页的「频道 / 节目单 / 播放设置」面板。
 *
 * <p>一套内容同时服务两种形态：手机竖屏 = 底部 sheet；电视 / 手机横屏 = 右侧抽屉。
 * 顶部有三个可聚焦 tab —— 纯方向键 + 确定键的遥控器也能从频道列表进入节目单 / 设置，
 * 设置里再提供「暂停直播 / 收藏当前频道 / 回到直播」，保证关键动作都能纯遥控完成。</p>
 *
 * <p>打开面板时 TvKeyRouter 让出按键（返回 false），方向键交给 Compose 焦点系统：
 * 进入 tab 后会自动把焦点放到当前频道行 / 正在播出节目 / 当前线路；返回键关闭面板。</p>
 */

private val PanelBgTop = Color(0xFF141923)
private val PanelBgBottom = Color(0xFF0B0E15)

@Composable
internal fun LivePlayerPanelOverlay(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    modifier: Modifier = Modifier,
) {
    val panel = state.panel ?: return
    val colors = CatClaw.colors
    BoxWithConstraints(modifier) {
        val compact = maxHeight < 520.dp || maxWidth < 800.dp
        val landscape = state.isLandscape
        val hPad = if (compact) 14.dp else 18.dp

        // 遮罩：点空白处关闭。用 pointerInput 而不是 clickable，避免进入遥控焦点顺序。
        Box(
            Modifier
                .fillMaxSize()
                .background(Color(0x99020306))
                .pointerInput(Unit) { detectTapGestures { actions.onClosePanel() } },
        )

        val sheetShape = if (landscape) {
            RoundedCornerShape(topStart = 22.dp, bottomStart = 22.dp)
        } else {
            RoundedCornerShape(topStart = 22.dp, topEnd = 22.dp)
        }
        Box(
            modifier = Modifier
                .align(if (landscape) Alignment.CenterEnd else Alignment.BottomCenter)
                .then(
                    if (landscape) {
                        Modifier.fillMaxHeight().width(if (compact) 420.dp else 466.dp)
                    } else {
                        Modifier.fillMaxWidth().fillMaxHeight(0.88f)
                    },
                )
                .windowInsetsPadding(
                    if (landscape) {
                        WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Top + WindowInsetsSides.Bottom)
                    } else {
                        WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom)
                    },
                )
                .imePadding()
                .clip(sheetShape)
                .background(Brush.verticalGradient(listOf(PanelBgTop, PanelBgBottom)))
                .border(1.dp, colors.hairlineStrong, sheetShape)
                // 让落在抽屉空白处的点按留在抽屉里，不穿透到遮罩
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        while (true) awaitPointerEvent()
                    }
                },
        ) {
            Column(Modifier.fillMaxSize()) {
                if (!landscape) {
                    Box(Modifier.fillMaxWidth().padding(top = 8.dp), contentAlignment = Alignment.Center) {
                        Box(Modifier.width(34.dp).height(4.dp).clip(RoundedCornerShape(99.dp)).background(Color.White.copy(alpha = 0.18f)))
                    }
                }
                PanelHeader(
                    panel = panel,
                    actions = actions,
                    compact = compact,
                    modifier = Modifier.padding(start = hPad, end = hPad, top = if (landscape) 16.dp else 9.dp),
                )
                PanelTabs(
                    panel = panel,
                    entriesCount = state.entries.size,
                    actions = actions,
                    compact = compact,
                    modifier = Modifier.padding(start = hPad, end = hPad, top = if (compact) 9.dp else 12.dp, bottom = if (compact) 8.dp else 10.dp),
                )
                Box(Modifier.weight(1f).fillMaxWidth()) {
                    when (panel) {
                        LivePlayerPanel.CHANNELS -> ChannelPanelContent(state, actions, compact, hPad)
                        LivePlayerPanel.EPG -> EpgPanelContent(state, actions, compact, hPad)
                        LivePlayerPanel.SETTINGS -> SettingsPanelContent(state, actions, compact, hPad)
                    }
                }
                PanelFooter(compact = compact, landscape = landscape, modifier = Modifier.padding(horizontal = hPad, vertical = if (compact) 7.dp else 9.dp))
            }
        }
    }
}

@Composable
private fun PanelHeader(
    panel: LivePlayerPanel,
    actions: LivePlayerActions,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val meta = livePlayerPanelMeta(panel)
    val subtitle = when (panel) {
        LivePlayerPanel.CHANNELS -> "按分组快速定位，确定键切换频道"
        LivePlayerPanel.EPG -> "选日期查看节目，往期节目支持回看"
        LivePlayerPanel.SETTINGS -> "线路、叠加信息与播放容错"
    }
    Row(modifier.fillMaxWidth(), verticalAlignment = Alignment.Top) {
        Column(Modifier.weight(1f)) {
            Text(
                text = meta.eyebrow,
                color = colors.brandSecondary,
                fontFamily = FontFamily.Monospace,
                fontSize = 8.sp,
                fontWeight = FontWeight.SemiBold,
                letterSpacing = 1.6.sp,
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = meta.title,
                color = colors.textPrimary,
                fontSize = if (compact) 19.sp else 22.sp,
                lineHeight = if (compact) 23.sp else 27.sp,
                fontWeight = FontWeight.ExtraBold,
                letterSpacing = 0.2.sp,
            )
            Spacer(Modifier.height(2.dp))
            Text(subtitle, color = colors.textTertiary, fontSize = if (compact) 9.sp else 10.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        LiveIconButton(
            icon = Icons.Default.Close,
            contentDescription = "关闭面板",
            onClick = actions.onClosePanel,
            size = if (compact) 30.dp else 34.dp,
            shape = CircleShape,
            containerColor = colors.surfaceElevated,
            tint = colors.textSecondary,
            borderColor = colors.hairline,
        )
    }
}

@Composable
private fun PanelTabs(
    panel: LivePlayerPanel,
    entriesCount: Int,
    actions: LivePlayerActions,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Row(modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
        LivePlayerPanel.values().forEach { item ->
            val selected = item == panel
            val shape = RoundedCornerShape(99.dp)
            val icon = when (item) {
                LivePlayerPanel.CHANNELS -> Icons.Default.GridView
                LivePlayerPanel.EPG -> Icons.Default.DateRange
                LivePlayerPanel.SETTINGS -> Icons.Default.Tune
            }
            val label = when (item) {
                LivePlayerPanel.CHANNELS -> if (entriesCount > 0) "频道 $entriesCount" else "频道"
                LivePlayerPanel.EPG -> "节目单"
                LivePlayerPanel.SETTINGS -> "播放设置"
            }
            Row(
                modifier = Modifier
                    .height(if (compact) 29.dp else 34.dp)
                    .clip(shape)
                    .then(
                        if (selected) Modifier.background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)))
                        else Modifier.background(colors.surfaceElevated).border(1.dp, colors.hairline, shape),
                    )
                    .focusRing(shape, scaleOnFocus = false)
                    .clickableNoRipple { actions.onOpenPanel(item) }
                    .padding(horizontal = if (compact) 9.dp else 11.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Icon(
                    icon,
                    contentDescription = null,
                    tint = if (selected) colors.onBrand else colors.textSecondary,
                    modifier = Modifier.size(if (compact) 11.dp else 13.dp),
                )
                Text(
                    label,
                    color = if (selected) colors.onBrand else colors.textSecondary,
                    fontSize = if (compact) 9.5.sp else 10.5.sp,
                    fontWeight = if (selected) FontWeight.ExtraBold else FontWeight.SemiBold,
                    maxLines = 1,
                )
            }
        }
    }
}

@Composable
private fun PanelFooter(compact: Boolean, landscape: Boolean, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    Row(modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(
            text = if (landscape) "方向键选择 · 确定键切换 · 返回关闭" else "点空白处或返回键关闭",
            color = colors.textTertiary.copy(alpha = 0.75f),
            fontSize = if (compact) 8.sp else 8.5.sp,
            letterSpacing = 0.3.sp,
            modifier = Modifier.weight(1f),
        )
        Text("LIVE PLAYER", color = colors.textTertiary.copy(alpha = 0.45f), fontFamily = FontFamily.Monospace, fontSize = 7.sp, letterSpacing = 1.sp)
    }
}

/* ===========================================================================
 * 频道列表
 * =========================================================================== */

@Composable
private fun ChannelPanelContent(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
    hPad: androidx.compose.ui.unit.Dp,
) {
    val colors = CatClaw.colors
    var query by remember { mutableStateOf("") }
    var group by remember { mutableStateOf<String?>(null) }
    val groups = remember(state.entries) { state.entries.map { it.group }.distinct() }
    val trimmed = query.trim()
    val filtered = remember(state.entries, group, trimmed) {
        state.entries.withIndex().filter { (_, e) ->
            (group == null || e.group == group) &&
                (trimmed.isEmpty() || e.name.contains(trimmed, ignoreCase = true) || e.group.contains(trimmed, ignoreCase = true))
        }
    }
    val targetIndex = if (filtered.any { it.index == state.index }) state.index else filtered.firstOrNull()?.index ?: -1
    val listState = rememberLazyListState()
    val targetFocus = remember { FocusRequester() }

    LaunchedEffect(group) {
        if (filtered.isEmpty()) return@LaunchedEffect
        val pos = filtered.indexOfFirst { it.index == targetIndex }.coerceAtLeast(0)
        runCatching { listState.scrollToItem(pos) }
        delay(160)
        runCatching { targetFocus.requestFocus() }
    }

    LazyColumn(
        state = listState,
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = hPad, end = hPad, bottom = 8.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        item(key = "channel-filters") {
            Column {
                LiveSearchField(
                    value = query,
                    onValueChange = { query = it },
                    modifier = Modifier.fillMaxWidth(),
                    compact = compact,
                    placeholder = "搜索频道 / 分组",
                )
                Spacer(Modifier.height(7.dp))
                Row(
                    modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    LiveGroupChip(text = "全部", count = state.entries.size, selected = group == null, onClick = { group = null }, compact = true)
                    groups.forEach { g ->
                        LiveGroupChip(
                            text = g,
                            count = state.entries.count { it.group == g },
                            selected = group == g,
                            onClick = { group = g },
                            compact = true,
                        )
                    }
                }
                Spacer(Modifier.height(3.dp))
            }
        }
        if (filtered.isEmpty()) {
            item(key = "channel-empty") {
                Column(
                    Modifier.fillMaxWidth().padding(top = 26.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text("没有匹配的频道", color = colors.textSecondary, fontSize = 13.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    Text("换个关键词，或清除筛选后再试", color = colors.textTertiary, fontSize = 10.sp)
                    Spacer(Modifier.height(10.dp))
                    PanelButton(text = "清除筛选", onClick = { query = ""; group = null })
                }
            }
        } else {
            itemsIndexed(filtered, key = { _, item -> "channel-${item.index}" }) { _, item ->
                ChannelPanelRow(
                    entry = item.value,
                    index = item.index,
                    selected = item.index == state.index,
                    favorite = item.value.favoriteKey in state.favorites,
                    onPick = { actions.onPickChannel(item.index) },
                    onToggleFavorite = { actions.onToggleFavorite(item.index) },
                    compact = compact,
                    modifier = if (item.index == targetIndex) Modifier.focusRequester(targetFocus) else Modifier,
                )
            }
        }
    }
}

@Composable
private fun ChannelPanelRow(
    entry: LiveEntry,
    index: Int,
    selected: Boolean,
    favorite: Boolean,
    onPick: () -> Unit,
    onToggleFavorite: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(13.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (selected) Brush.linearGradient(listOf(colors.brand.copy(alpha = 0.17f), colors.surfaceElevated))
                else SolidColor(colors.surface),
            )
            .border(1.dp, if (selected) colors.brand.copy(alpha = 0.58f) else colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onPick)
            .padding(start = 8.dp, end = 3.dp, top = if (compact) 5.dp else 6.dp, bottom = if (compact) 5.dp else 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(7.dp),
    ) {
        Text(
            text = livePlayerChannelShort(index),
            fontFamily = FontFamily.Monospace,
            fontSize = if (compact) 8.sp else 9.sp,
            color = if (selected) colors.brandSecondary else colors.textTertiary,
            modifier = Modifier.width(18.dp),
            maxLines = 1,
        )
        ChannelEmblem(spec = liveEmblemSpec(entry.name, entry.group), size = if (compact) 28.dp else 32.dp)
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                Text(
                    text = entry.name,
                    color = colors.textPrimary,
                    fontSize = if (compact) 11.5.sp else 12.5.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (selected) {
                    Row(
                        modifier = Modifier
                            .clip(RoundedCornerShape(5.dp))
                            .background(colors.brand.copy(alpha = 0.16f))
                            .padding(horizontal = 4.dp, vertical = 1.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(3.dp),
                    ) {
                        Box(Modifier.size(3.dp).clip(CircleShape).background(colors.brandSecondary))
                        Text("ON AIR", color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = 6.5.sp, fontWeight = FontWeight.ExtraBold, letterSpacing = 0.4.sp)
                    }
                }
            }
            Spacer(Modifier.height(2.dp))
            Text(
                text = "${entry.group} · ${if (entry.sources.size > 1) "${entry.sources.size} 条线路" else "单线路"}",
                color = colors.textTertiary,
                fontSize = 8.5.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        PlayerIconTap(
            icon = if (favorite) Icons.Default.Star else Icons.Default.StarBorder,
            contentDescription = if (favorite) "取消收藏 ${entry.name}" else "收藏 ${entry.name}",
            onClick = onToggleFavorite,
            tint = if (favorite) colors.brandSecondary else colors.textTertiary,
            size = if (compact) 30.dp else 32.dp,
        )
    }
}

/* ===========================================================================
 * 节目单
 * =========================================================================== */

@Composable
private fun EpgPanelContent(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
    hPad: androidx.compose.ui.unit.Dp,
) {
    val colors = CatClaw.colors
    val items = state.epgItems
    val dayLabel = epgDayLabel(state.epgDayOffset, state.nowMs)
    val liveIdx = if (state.epgDayOffset == 0) items.indexOfFirst { it.isLive(state.nowMs) } else -1
    val targetIndex = if (liveIdx >= 0) liveIdx else if (items.isNotEmpty()) 0 else -1
    val listState = rememberLazyListState()
    val targetFocus = remember { FocusRequester() }
    val emptyFocus = remember { FocusRequester() }

    LaunchedEffect(state.epgDayOffset, state.epgLoading, items) {
        if (state.epgLoading || items.isEmpty()) return@LaunchedEffect
        val pos = if (liveIdx > 0) liveIdx - 1 else 0
        runCatching { listState.scrollToItem(pos) }
        delay(160)
        runCatching { targetFocus.requestFocus() }
    }
    LaunchedEffect(state.epgLoading, items) {
        if (!state.epgLoading && items.isEmpty()) {
            delay(100)
            runCatching { emptyFocus.requestFocus() }
        }
    }

    Column(Modifier.fillMaxSize()) {
        // 7 天日期条
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = hPad),
            horizontalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            EpgDayOffsets.forEach { offset ->
                val selected = offset == state.epgDayOffset
                val shape = RoundedCornerShape(9.dp)
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .height(if (compact) 32.dp else 36.dp)
                        .clip(shape)
                        .then(
                            if (selected) Modifier.background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)))
                            else Modifier.background(colors.surface).border(1.dp, colors.hairline, shape),
                        )
                        .focusRing(shape, scaleOnFocus = false)
                        .clickableNoRipple { actions.onEpgDayChange(offset) },
                    contentAlignment = Alignment.Center,
                ) {
                    Text(
                        text = epgDayLabel(offset, state.nowMs),
                        color = if (selected) colors.onBrand else colors.textSecondary,
                        fontSize = if (compact) 8.5.sp else 9.5.sp,
                        fontWeight = if (selected) FontWeight.ExtraBold else FontWeight.Medium,
                        maxLines = 1,
                    )
                }
            }
        }
        // 当前频道行
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = hPad).padding(top = if (compact) 8.dp else 11.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(7.dp),
        ) {
            state.entry?.let { e ->
                ChannelEmblem(spec = liveEmblemSpec(e.name, e.group), size = if (compact) 28.dp else 30.dp)
                Column(Modifier.weight(1f)) {
                    Text(e.name, color = colors.textPrimary, fontSize = if (compact) 11.5.sp else 12.5.sp, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        text = "$dayLabel · ${if (state.epgLoading) "正在加载" else "${items.size} 个节目"}",
                        color = colors.textTertiary,
                        fontFamily = FontFamily.Monospace,
                        fontSize = 8.sp,
                        maxLines = 1,
                    )
                }
            }
            if (state.canReplay) {
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(6.dp))
                        .background(colors.brand.copy(alpha = 0.12f))
                        .border(1.dp, colors.brand.copy(alpha = 0.28f), RoundedCornerShape(6.dp))
                        .padding(horizontal = 6.dp, vertical = 3.dp),
                ) {
                    Text("往期可回看", color = colors.brandSecondary, fontSize = 8.sp, fontWeight = FontWeight.SemiBold)
                }
            }
        }
        Spacer(Modifier.height(if (compact) 6.dp else 8.dp))

        Box(Modifier.weight(1f).fillMaxWidth()) {
            when {
                state.epgLoading -> {
                    Column(Modifier.fillMaxSize().padding(top = if (compact) 28.dp else 48.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                        CircularProgressIndicator(color = colors.brandSecondary, strokeWidth = 2.5.dp, modifier = Modifier.size(24.dp))
                        Spacer(Modifier.height(9.dp))
                        Text("正在加载节目单…", color = colors.textSecondary, fontSize = 11.5.sp)
                        Spacer(Modifier.height(3.dp))
                        Text("$dayLabel · ${state.entry?.name.orEmpty()}", color = colors.textTertiary, fontSize = 9.sp)
                    }
                }
                items.isEmpty() -> {
                    Column(Modifier.fillMaxSize().padding(top = if (compact) 24.dp else 42.dp, start = hPad, end = hPad), horizontalAlignment = Alignment.CenterHorizontally) {
                        Box(
                            Modifier.size(if (compact) 38.dp else 48.dp).clip(CircleShape).background(colors.surfaceElevated).border(1.dp, colors.hairline, CircleShape),
                            contentAlignment = Alignment.Center,
                        ) {
                            Icon(Icons.Default.DateRange, contentDescription = null, tint = colors.textTertiary, modifier = Modifier.size(if (compact) 18.dp else 22.dp))
                        }
                        Spacer(Modifier.height(9.dp))
                        Text("暂无节目单", color = colors.textPrimary, fontSize = 13.sp, fontWeight = FontWeight.Bold)
                        Spacer(Modifier.height(3.dp))
                        Text("$dayLabel 没有节目信息，或 EPG 接口暂时不可用", color = colors.textTertiary, fontSize = 9.5.sp, lineHeight = 14.sp)
                        Spacer(Modifier.height(10.dp))
                        PanelButton(
                            text = "重新加载",
                            onClick = actions.onReloadEpg,
                            primary = true,
                            modifier = Modifier.focusRequester(emptyFocus),
                        )
                    }
                }
                else -> {
                    LazyColumn(
                        state = listState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(start = hPad, end = hPad, bottom = 8.dp),
                        verticalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        // key 用「序号 + 开始时间」：同一时段同名节目（如连续广告）不会触发 LazyColumn 重复 key 崩溃
                        itemsIndexed(items, key = { idx, item -> "epg-$idx-${item.startMs}" }) { idx, item ->
                            val live = state.epgDayOffset == 0 && item.isLive(state.nowMs)
                            val past = item.endMs <= state.nowMs
                            val future = item.startMs > state.nowMs
                            EpgPanelRow(
                                item = item,
                                live = live,
                                past = past,
                                future = future,
                                canReplay = state.canReplay && past && !live,
                                nowMs = state.nowMs,
                                compact = compact,
                                onClick = { actions.onEpgPick(item) },
                                onReplay = { actions.onEpgReplay(item) },
                                modifier = if (idx == targetIndex) Modifier.focusRequester(targetFocus) else Modifier,
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun EpgPanelRow(
    item: EpgItem,
    live: Boolean,
    past: Boolean,
    future: Boolean,
    canReplay: Boolean,
    nowMs: Long,
    compact: Boolean,
    onClick: () -> Unit,
    onReplay: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    val progress = if (live) item.progress(nowMs) else 0f
    val pct = (progress * 100f).roundToInt().coerceIn(0, 100)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (live) Brush.linearGradient(listOf(colors.brand.copy(alpha = 0.16f), colors.surfaceElevated))
                else SolidColor(colors.surface),
            )
            .border(1.dp, if (live) colors.brand.copy(alpha = 0.5f) else colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(start = 9.dp, end = if (canReplay) 6.dp else 9.dp, top = if (compact) 6.dp else 8.dp, bottom = if (compact) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Column(Modifier.width(if (compact) 38.dp else 44.dp)) {
            Text(
                text = formatEpgTime(item.startMs),
                color = if (live) colors.brandSecondary else if (future) colors.textSecondary else colors.textPrimary,
                fontFamily = FontFamily.Monospace,
                fontSize = if (compact) 10.sp else 11.sp,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = formatEpgTime(item.endMs),
                color = colors.textTertiary,
                fontFamily = FontFamily.Monospace,
                fontSize = 8.sp,
                maxLines = 1,
            )
        }
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                Text(
                    text = item.title,
                    color = if (future) colors.textSecondary else colors.textPrimary,
                    fontSize = if (compact) 11.sp else 12.sp,
                    fontWeight = if (live) FontWeight.ExtraBold else FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (live) {
                    Row(
                        modifier = Modifier.clip(RoundedCornerShape(5.dp)).background(colors.brand.copy(alpha = 0.16f)).padding(horizontal = 4.dp, vertical = 1.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(3.dp),
                    ) {
                        Box(Modifier.size(3.dp).clip(CircleShape).background(colors.brandSecondary))
                        Text("LIVE", color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = 6.5.sp, fontWeight = FontWeight.ExtraBold)
                    }
                }
            }
            Spacer(Modifier.height(if (live) 5.dp else 3.dp))
            if (live) {
                PlayerReadOnlyProgress(progress, Modifier.fillMaxWidth())
                Spacer(Modifier.height(3.dp))
                Text("正在播出 · 已播 $pct% · ${formatEpgTime(item.endMs)} 结束", color = colors.textTertiary, fontFamily = FontFamily.Monospace, fontSize = 7.5.sp, maxLines = 1)
            } else {
                Text(
                    text = when {
                        canReplay -> "往期节目 · ${formatEpgTime(item.startMs)} — ${formatEpgTime(item.endMs)}"
                        past -> "已播完 · 该频道不支持回看"
                        future -> "预告 · 尚未开始"
                        else -> "${formatEpgTime(item.startMs)} — ${formatEpgTime(item.endMs)}"
                    },
                    color = colors.textTertiary,
                    fontSize = 8.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        when {
            canReplay -> {
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(8.dp))
                        .background(colors.brand.copy(alpha = 0.15f))
                        .border(1.dp, colors.brand.copy(alpha = 0.42f), RoundedCornerShape(8.dp))
                        .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                        .clickableNoRipple(onReplay)
                        .padding(horizontal = 8.dp, vertical = 5.dp),
                ) {
                    Text("回看", color = colors.brandSecondary, fontSize = 9.sp, fontWeight = FontWeight.Bold, maxLines = 1)
                }
            }
            live -> {
                // 正在播出：右侧留给进度信息，不放按钮
            }
            past -> Text("已播", color = colors.textTertiary, fontSize = 8.sp, maxLines = 1)
            future -> Text("预告", color = colors.textTertiary, fontSize = 8.sp, maxLines = 1)
        }
    }
}

/* ===========================================================================
 * 播放设置
 * =========================================================================== */

@Composable
private fun SettingsPanelContent(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
    hPad: androidx.compose.ui.unit.Dp,
) {
    val colors = CatClaw.colors
    val entry = state.entry
    val sources = entry?.sources.orEmpty()
    val firstFocus = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        delay(150)
        runCatching { firstFocus.requestFocus() }
    }
    val timeoutSec = livePlayerTimeoutSeconds(state.timeoutIndex)
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = hPad, end = hPad, bottom = 10.dp),
        verticalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        item(key = "settings-lines-label") {
            PanelSectionLabel("线路", "当前频道 ${sources.size} 条线路 · 也可随时用 ← → 切换")
        }
        itemsIndexed(sources, key = { i, s -> "settings-line-$i-${s.url}" }) { i, s ->
            SettingsLineRow(
                index = i,
                total = sources.size,
                url = s.url,
                selected = i == state.sourceIndex,
                onClick = { actions.onPickLine(i) },
                compact = compact,
                // 焦点固定落在第一条线路（始终可见），再用方向键上下移动；避免当前线路在列表外导致焦点落空。
                modifier = if (i == 0) Modifier.focusRequester(firstFocus) else Modifier,
            )
        }
        item(key = "settings-overlay-label") {
            PanelSectionLabel("直播叠加", "横屏 / 电视上的时间、网速与分辨率；与「设置 → 直播」同步")
        }
        item(key = "settings-show-time") {
            SettingsToggleRow(
                title = "显示时钟",
                subtitle = "右上角当前时间与日期",
                checked = state.showTime,
                onClick = actions.onToggleShowTime,
                compact = compact,
            )
        }
        item(key = "settings-show-speed") {
            SettingsToggleRow(
                title = "显示网速",
                subtitle = "播放器带宽估计（占位为实时码率）",
                checked = state.showSpeed,
                onClick = actions.onToggleShowSpeed,
                compact = compact,
            )
        }
        item(key = "settings-show-resolution") {
            SettingsToggleRow(
                title = "显示分辨率",
                subtitle = "拿到画面尺寸后显示 1080P / 720P 等",
                checked = state.showResolution,
                onClick = actions.onToggleShowResolution,
                compact = compact,
            )
        }
        item(key = "settings-timeout-label") {
            PanelSectionLabel("播放容错", "缓冲超时后先切同频道线路，线路用完再换台")
        }
        item(key = "settings-timeout") {
            SettingsValueRow(
                title = "缓冲超时自动换源",
                subtitle = "超过 $timeoutSec 秒仍无画面时触发 · 点按循环 5–30 秒",
                value = "$timeoutSec 秒",
                onClick = actions.onCycleTimeout,
                compact = compact,
            )
        }
        item(key = "settings-control-label") {
            PanelSectionLabel("播放控制", "纯方向键 + 确定键的遥控器也能完成下列动作")
        }
        item(key = "settings-pause") {
            SettingsActionRow(
                icon = if (state.paused) Icons.Default.PlayArrow else Icons.Default.Pause,
                title = if (state.paused) "继续播放" else "暂停直播",
                subtitle = if (state.paused) "继续后将回到直播的当前时刻" else "直播不提供拖动；暂停只是定格画面",
                onClick = actions.onTogglePause,
                compact = compact,
            )
        }
        item(key = "settings-favorite") {
            SettingsActionRow(
                icon = if (state.isFavorite) Icons.Default.Star else Icons.Default.StarBorder,
                title = if (state.isFavorite) "取消收藏当前频道" else "收藏当前频道",
                subtitle = entry?.name ?: "—",
                onClick = { actions.onToggleFavorite(state.index) },
                compact = compact,
            )
        }
        if (state.program.isReplay) {
            item(key = "settings-golive") {
                SettingsActionRow(
                    icon = Icons.Default.LiveTv,
                    title = "回到直播",
                    subtitle = "结束回看，回到 ${entry?.name.orEmpty()} 的直播信号",
                    onClick = actions.onGoLive,
                    compact = compact,
                    accent = true,
                )
            }
        }
        item(key = "settings-footnote") {
            Text(
                text = "提示：超时换源、显示时钟 / 网速 / 分辨率与全局「设置 → 直播」共用同一份偏好；切换后立即生效并持久化。",
                color = colors.textTertiary.copy(alpha = 0.72f),
                fontSize = 8.sp,
                lineHeight = 12.sp,
                modifier = Modifier.padding(top = 4.dp, bottom = 2.dp),
            )
        }
    }
}

@Composable
private fun PanelSectionLabel(title: String, subtitle: String, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    Column(modifier.padding(top = 7.dp, bottom = 1.dp)) {
        Text(
            text = title,
            color = colors.brandSecondary,
            fontFamily = FontFamily.Monospace,
            fontSize = 8.5.sp,
            fontWeight = FontWeight.SemiBold,
            letterSpacing = 1.2.sp,
        )
        Spacer(Modifier.height(1.dp))
        Text(subtitle, color = colors.textTertiary, fontSize = 8.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun SettingsLineRow(
    index: Int,
    total: Int,
    url: String,
    selected: Boolean,
    onClick: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (selected) Brush.linearGradient(listOf(colors.brand.copy(alpha = 0.14f), colors.surfaceElevated))
                else SolidColor(colors.surface),
            )
            .border(1.dp, if (selected) colors.brand.copy(alpha = 0.52f) else colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 9.dp, vertical = if (compact) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Box(
            Modifier.size(16.dp).clip(CircleShape)
                .then(if (selected) Modifier.background(colors.brand.copy(alpha = 0.18f)).border(2.dp, colors.brand, CircleShape) else Modifier.border(1.5.dp, colors.hairlineStrong, CircleShape)),
            contentAlignment = Alignment.Center,
        ) {
            if (selected) Box(Modifier.size(7.dp).clip(CircleShape).background(colors.brandSecondary))
        }
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                Text(
                    text = "线路 ${index + 1}",
                    color = if (selected) colors.brandSecondary else colors.textPrimary,
                    fontSize = if (compact) 11.sp else 12.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1,
                )
                if (selected) {
                    Text("当前", color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = 7.sp, modifier = Modifier.clip(RoundedCornerShape(4.dp)).background(colors.brandSoft).padding(horizontal = 4.dp, vertical = 1.dp))
                }
                if (total > 1) {
                    Text(livePlayerSourceLabel(index, total), color = colors.textTertiary, fontFamily = FontFamily.Monospace, fontSize = 7.5.sp)
                }
            }
            Spacer(Modifier.height(2.dp))
            Text(
                text = "直播源 ${hostOf(url).ifBlank { "—" }}",
                color = colors.textTertiary,
                fontFamily = FontFamily.Monospace,
                fontSize = 8.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Icon(Icons.Default.ChevronRight, contentDescription = null, tint = if (selected) colors.brandSecondary else colors.textTertiary, modifier = Modifier.size(14.dp))
    }
}

@Composable
private fun SettingsToggleRow(
    title: String,
    subtitle: String,
    checked: Boolean,
    onClick: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(colors.surface)
            .border(1.dp, colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 10.dp, vertical = if (compact) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, color = colors.textPrimary, fontSize = if (compact) 11.sp else 12.sp, fontWeight = FontWeight.Bold, maxLines = 1)
            Spacer(Modifier.height(1.dp))
            Text(subtitle, color = colors.textTertiary, fontSize = 8.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        PlayerSwitch(checked)
    }
}

@Composable
private fun PlayerSwitch(checked: Boolean) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .width(36.dp)
            .height(20.dp)
            .clip(RoundedCornerShape(99.dp))
            .background(if (checked) colors.brand else colors.surfaceSunken)
            .border(1.dp, if (checked) colors.brandSecondary.copy(alpha = 0.4f) else colors.hairline, RoundedCornerShape(99.dp))
            .padding(3.dp),
        horizontalArrangement = if (checked) Arrangement.End else Arrangement.Start,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(14.dp).clip(CircleShape).background(if (checked) colors.onBrand else colors.textTertiary))
    }
}

@Composable
private fun SettingsValueRow(
    title: String,
    subtitle: String,
    value: String,
    onClick: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(colors.surface)
            .border(1.dp, colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 10.dp, vertical = if (compact) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, color = colors.textPrimary, fontSize = if (compact) 11.sp else 12.sp, fontWeight = FontWeight.Bold, maxLines = 1)
            Spacer(Modifier.height(1.dp))
            Text(subtitle, color = colors.textTertiary, fontSize = 8.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Text(value, color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = if (compact) 11.sp else 12.sp, fontWeight = FontWeight.Bold, maxLines = 1)
        Icon(Icons.Default.ChevronRight, contentDescription = null, tint = colors.textTertiary, modifier = Modifier.size(14.dp))
    }
}

@Composable
private fun SettingsActionRow(
    icon: ImageVector,
    title: String,
    subtitle: String,
    onClick: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
    accent: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(if (accent) Brush.linearGradient(listOf(colors.brand.copy(alpha = 0.15f), colors.surfaceElevated)) else SolidColor(colors.surface))
            .border(1.dp, if (accent) colors.brand.copy(alpha = 0.42f) else colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 9.dp, vertical = if (compact) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Box(
            Modifier.size(if (compact) 26.dp else 29.dp).clip(RoundedCornerShape(8.dp)).background(colors.surfaceElevated).border(1.dp, colors.hairline, RoundedCornerShape(8.dp)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = null, tint = if (accent) colors.brandSecondary else colors.textSecondary, modifier = Modifier.size(if (compact) 13.dp else 15.dp))
        }
        Column(Modifier.weight(1f)) {
            Text(title, color = if (accent) colors.brandSecondary else colors.textPrimary, fontSize = if (compact) 11.sp else 12.sp, fontWeight = FontWeight.Bold, maxLines = 1)
            Spacer(Modifier.height(1.dp))
            Text(subtitle, color = colors.textTertiary, fontSize = 8.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Icon(Icons.Default.ChevronRight, contentDescription = null, tint = colors.textTertiary, modifier = Modifier.size(14.dp))
    }
}

/* ---------- 面板里的小控件 ---------- */

@Composable
private fun PanelButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    primary: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(10.dp)
    Box(
        modifier = modifier
            .height(34.dp)
            .clip(shape)
            .then(
                if (primary) Modifier.background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)))
                else Modifier.background(colors.surfaceElevated).border(1.dp, colors.hairlineStrong, shape),
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 14.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, color = if (primary) colors.onBrand else colors.textPrimary, fontSize = 10.5.sp, fontWeight = FontWeight.Bold, maxLines = 1)
    }
}

@Composable
private fun PlayerIconTap(
    icon: ImageVector,
    contentDescription: String,
    onClick: () -> Unit,
    tint: Color,
    size: androidx.compose.ui.unit.Dp,
    modifier: Modifier = Modifier,
) {
    Box(
        modifier = modifier
            .size(size)
            .clip(CircleShape)
            .focusRing(CircleShape, scaleOnFocus = false)
            .clickableNoRipple(onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(icon, contentDescription = contentDescription, tint = tint, modifier = Modifier.size(size * 0.52f))
    }
}
