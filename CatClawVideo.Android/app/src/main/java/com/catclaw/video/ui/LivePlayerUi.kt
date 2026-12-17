package com.catclaw.video.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.ChevronLeft
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.DateRange
import androidx.compose.material.icons.filled.Fullscreen
import androidx.compose.material.icons.filled.GridView
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw

/* ===========================================================================
 * 新版直播播放页 UI（不复用点播 PlayerScreen 的控制层）
 *   - 手机竖屏：上方 16:9 直播画面 + 下方「直播控制台」
 *   - 电视 / 手机横屏：全屏画面 + 自动收起的直播叠加（ON AIR · LIVE PLAYER）
 * 视频画面由外部传入 `video`，@Preview 可替换成占位图，不依赖 ExoPlayer。
 * =========================================================================== */

private val ScreenShade = Color(0xEE05070C)
private val GlassDark = Color(0x99101218)
private val GlassBorder = Color.White.copy(alpha = 0.16f)

@Composable
internal fun LivePlayerPortrait(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    video: @Composable (Modifier) -> Unit,
) {
    val colors = CatClaw.colors
    BoxWithConstraints(Modifier.fillMaxSize().background(Color.Black)) {
        val narrow = maxWidth < 360.dp
        Column(
            Modifier
                .fillMaxSize()
                .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom))
                .background(colors.background),
        ) {
            PortraitVideo(state, actions, video, narrow)
            Box(Modifier.weight(1f).fillMaxWidth()) {
                PortraitConsole(
                    state = state,
                    actions = actions,
                    narrow = narrow,
                    modifier = Modifier
                        .fillMaxSize()
                        .offset(y = (-10).dp)
                        .clip(RoundedCornerShape(topStart = 20.dp, topEnd = 20.dp))
                        .background(Brush.verticalGradient(listOf(Color(0xFF0C0F17), colors.background)))
                        .verticalScroll(rememberScrollState())
                        .padding(start = if (narrow) 12.dp else 16.dp, end = if (narrow) 12.dp else 16.dp, top = 10.dp, bottom = 24.dp),
                )
            }
        }
        if (state.panel != null) {
            LivePlayerPanelOverlay(state, actions, Modifier.fillMaxSize().zIndex(30f))
        }
        PlayerToast(state, landscape = false, bottom = 24.dp, modifier = Modifier.align(Alignment.BottomCenter).zIndex(50f))
    }
}

@Composable
internal fun LivePlayerLandscape(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    video: @Composable (Modifier) -> Unit,
) {
    val colors = CatClaw.colors
    val latestActions by rememberUpdatedState(actions)
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        BoxWithConstraints(Modifier.fillMaxSize()) {
            val compact = maxHeight < 520.dp || maxWidth < 800.dp
            video(Modifier.fillMaxSize())
            // 点空白画面：显示 / 收起控制栏
            Box(
                Modifier
                    .matchParentSize()
                    .pointerInput(Unit) {
                        detectTapGestures(
                            onTap = { latestActions.onVideoTap() },
                            onDoubleTap = { latestActions.onVideoDoubleTap() },
                        )
                    },
            )
            Box(
                Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom)),
            ) {
                AnimatedVisibility(
                    visible = state.controlsVisible,
                    enter = fadeIn(tween(180)),
                    exit = fadeOut(tween(220)),
                    modifier = Modifier.fillMaxSize(),
                ) {
                    Box(Modifier.fillMaxSize()) {
                        Box(
                            Modifier
                                .fillMaxSize()
                                .background(
                                    Brush.verticalGradient(
                                        colorStops = arrayOf(
                                            0f to Color(0xE806070C),
                                            0.30f to Color.Transparent,
                                            0.56f to Color.Transparent,
                                            0.84f to Color(0xD906070C),
                                            1f to Color(0xF206070C),
                                        ),
                                    ),
                                ),
                        )
                        LandscapeTopBar(state, actions, compact, Modifier.align(Alignment.TopCenter))
                        LandscapeArrows(state, actions, compact)
                        LandscapeBottomBar(state, actions, compact, Modifier.align(Alignment.BottomCenter))
                    }
                }

                val zapIndex = state.zapEntryIndex
                val zapEntry = zapIndex?.let { state.entries.getOrNull(it) }
                if (zapEntry != null) {
                    val zapTitle = if (state.zapEntryIndex == state.index && !state.program.waiting) state.program.title else "正在接入直播画面…"
                    PlayerZapHud(
                        entry = zapEntry,
                        channelNo = livePlayerChannelNo(zapIndex),
                        title = zapTitle,
                        compact = compact,
                        modifier = Modifier.align(Alignment.CenterStart).padding(start = if (compact) 16.dp else 26.dp),
                    )
                }
                PlayerNumberOverlay(state, compact, Modifier.align(Alignment.TopEnd))

                when {
                    state.error != null -> PlayerErrorOverlay(
                        compact = compact,
                        error = state.error,
                        sourceLabel = state.sourceLabel,
                        canSwitchLine = state.sourceCount > 1,
                        canPrev = state.entries.size > 1,
                        onRetry = actions.onRetry,
                        onSwitchLine = {
                            if (state.sourceCount > 1) actions.onPickLine((state.sourceIndex + 1) % state.sourceCount)
                        },
                        onPrevChannel = actions.onPrevChannel,
                        modifier = Modifier.fillMaxSize(),
                    )
                    state.paused -> PlayerPausedOverlay(
                        compact = compact,
                        channelName = state.entry?.name.orEmpty(),
                        onResume = actions.onTogglePause,
                        modifier = Modifier.fillMaxSize(),
                    )
                    state.buffering -> PlayerBufferingOverlay(
                        compact = compact,
                        sourceLabel = state.sourceLabel,
                        timeoutSeconds = livePlayerTimeoutSeconds(state.timeoutIndex),
                        modifier = Modifier.fillMaxSize(),
                    )
                }
            }
            if (state.panel != null) {
                LivePlayerPanelOverlay(state, actions, Modifier.fillMaxSize().zIndex(30f))
            }
            PlayerToast(state, landscape = true, bottom = if (compact) 112.dp else 150.dp, modifier = Modifier.align(Alignment.BottomCenter).zIndex(50f))
        }
    }
}

/* ===========================================================================
 * 手机竖屏：画面 + 控制台
 * =========================================================================== */

@Composable
private fun PortraitVideo(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    video: @Composable (Modifier) -> Unit,
    narrow: Boolean,
) {
    val colors = CatClaw.colors
    val latestActions by rememberUpdatedState(actions)
    val entry = state.entry
    val spec = entry?.let { liveEmblemSpec(it.name, it.group) }
    Box(Modifier.fillMaxWidth().aspectRatio(16f / 9f).background(Color.Black)) {
        video(Modifier.fillMaxSize())
        // 点画面：单击唤出 / 收起视频控制层，双击暂停 / 继续
        Box(
                Modifier
                    .matchParentSize()
                    .pointerInput(Unit) {
                        detectTapGestures(
                            onTap = { latestActions.onVideoTap() },
                            onDoubleTap = { latestActions.onVideoDoubleTap() },
                        )
                    },
        )
        // 竖屏的视频控制层同样 4s 自动收起（下方直播控制台保留）；单击画面重新唤出。
        AnimatedVisibility(
            visible = state.controlsVisible,
            enter = fadeIn(tween(180)),
            exit = fadeOut(tween(220)),
            modifier = Modifier.fillMaxSize(),
        ) {
            Box(Modifier.fillMaxSize()) {
                Box(
                    Modifier
                        .matchParentSize()
                        .background(
                            Brush.verticalGradient(
                                colorStops = arrayOf(
                                    0f to Color(0x8003050A),
                                    0.27f to Color.Transparent,
                                    0.55f to Color.Transparent,
                                    1f to Color(0xC403050A),
                                ),
                            ),
                        ),
                )
                // 顶栏：返回 / 状态 / 全屏
                Box(Modifier.fillMaxWidth().padding(horizontal = 10.dp, vertical = 10.dp)) {
                    LiveIconButton(
                        icon = Icons.AutoMirrored.Filled.ArrowBack,
                        contentDescription = "返回直播列表",
                        onClick = actions.onBack,
                        modifier = Modifier.align(Alignment.CenterStart),
                        size = 34.dp,
                        shape = CircleShape,
                        containerColor = Color(0x80080A0F),
                        tint = Color.White,
                        borderColor = GlassBorder,
                    )
                    PlayerPill(state.pillKind, Modifier.align(Alignment.Center))
                    if (state.canGoFullscreen) {
                        LiveIconButton(
                            icon = Icons.Default.Fullscreen,
                            contentDescription = "全屏横屏观看",
                            onClick = actions.onEnterFullscreen,
                            modifier = Modifier.align(Alignment.CenterEnd),
                            size = 34.dp,
                            shape = CircleShape,
                            containerColor = Color(0x80080A0F),
                            tint = Color.White,
                            borderColor = GlassBorder,
                        )
                    }
                }
                // 底栏：暂停 / 线路 / 分辨率 / 频道水印
                Row(
                    modifier = Modifier.align(Alignment.BottomStart).fillMaxWidth().padding(horizontal = 10.dp).padding(bottom = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    PlayerGlassChip(
                        icon = if (state.paused) Icons.Default.PlayArrow else Icons.Default.Pause,
                        text = if (state.paused) "继续" else "暂停",
                        onClick = actions.onTogglePause,
                    )
                    PlayerGlassChip(
                        icon = Icons.Default.SwapHoriz,
                        text = state.sourceLabel,
                        onClick = {
                            if (state.sourceCount > 1) actions.onPickLine((state.sourceIndex + 1) % state.sourceCount)
                            else actions.onPickLine(state.sourceIndex)
                        },
                    )
                    if (state.showResolution) {
                        state.resolutionText?.let { PlayerStaticChip(it) }
                    }
                    Spacer(Modifier.weight(1f))
                    if (entry != null && spec != null) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                            ChannelEmblem(spec = spec, size = 28.dp)
                            Text(
                                text = entry.name,
                                color = Color.White,
                                fontSize = 10.sp,
                                fontWeight = FontWeight.Bold,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.widthIn(max = 108.dp),
                            )
                        }
                    }
                }
            }
        }
        // 状态浮层（错误 > 暂停 > 缓冲）
        when {
            state.error != null -> PlayerErrorOverlay(
                compact = true,
                error = state.error,
                sourceLabel = state.sourceLabel,
                canSwitchLine = state.sourceCount > 1,
                canPrev = state.entries.size > 1,
                onRetry = actions.onRetry,
                onSwitchLine = {
                    if (state.sourceCount > 1) actions.onPickLine((state.sourceIndex + 1) % state.sourceCount)
                },
                onPrevChannel = actions.onPrevChannel,
                modifier = Modifier.fillMaxSize(),
            )
            state.paused -> PlayerPausedOverlay(
                compact = true,
                channelName = entry?.name.orEmpty(),
                onResume = actions.onTogglePause,
                modifier = Modifier.fillMaxSize(),
            )
            state.buffering -> PlayerBufferingOverlay(
                compact = true,
                sourceLabel = state.sourceLabel,
                timeoutSeconds = livePlayerTimeoutSeconds(state.timeoutIndex),
                modifier = Modifier.fillMaxSize(),
            )
        }
        val zeIndex = state.zapEntryIndex
        val ze = zeIndex?.let { state.entries.getOrNull(it) }
        if (ze != null && state.error == null && !state.paused && !state.buffering) {
            val zspec = liveEmblemSpec(ze.name, ze.group)
            Row(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .padding(horizontal = 10.dp)
                    .padding(top = 52.dp)
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(Color(0xD4080A10))
                    .border(1.dp, GlassBorder, RoundedCornerShape(12.dp))
                    .padding(horizontal = 9.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                ChannelEmblem(spec = zspec, size = 30.dp)
                Column(Modifier.weight(1f)) {
                    Text(
                        text = "${livePlayerChannelNo(zeIndex)} · ${ze.group}",
                        fontFamily = FontFamily.Monospace,
                        fontSize = 7.5.sp,
                        color = colors.brandSecondary,
                        letterSpacing = 1.sp,
                        maxLines = 1,
                    )
                    Text(
                        text = ze.name,
                        color = Color.White,
                        fontSize = 14.sp,
                        fontWeight = FontWeight.ExtraBold,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        text = if (state.zapEntryIndex == state.index && !state.program.waiting) state.program.title else "正在接入直播画面…",
                        color = colors.textSecondary,
                        fontSize = 9.5.sp,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
    }
}

@Composable
private fun PortraitConsole(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    narrow: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val entry = state.entry
    val program = state.program
    val spec = entry?.let { liveEmblemSpec(it.name, it.group) }
    Column(modifier) {
        // 频道 / 节目标题
        Row(Modifier.fillMaxWidth().padding(top = 6.dp), verticalAlignment = Alignment.Bottom) {
            Column(Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                    Box(
                        Modifier.size(5.dp).clip(CircleShape)
                            .background(if (program.isReplay) colors.brandSecondary else colors.danger),
                    )
                    Text(
                        text = "${if (program.isReplay) "REPLAY" else "ON AIR"} · ${entry?.group.orEmpty()} · ${livePlayerChannelNo(state.index)}",
                        fontFamily = FontFamily.Monospace,
                        fontSize = 8.5.sp,
                        letterSpacing = 1.3.sp,
                        color = colors.brandSecondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                Spacer(Modifier.height(4.dp))
                Text(
                    text = entry?.name ?: "直播",
                    color = colors.textPrimary,
                    fontSize = if (narrow) 23.sp else 27.sp,
                    lineHeight = if (narrow) 28.sp else 33.sp,
                    fontWeight = FontWeight.ExtraBold,
                    letterSpacing = 0.2.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            val fav = state.isFavorite
            LiveIconButton(
                icon = if (fav) Icons.Default.Star else Icons.Default.StarBorder,
                contentDescription = if (fav) "取消收藏 ${entry?.name.orEmpty()}" else "收藏 ${entry?.name.orEmpty()}",
                onClick = { actions.onToggleFavorite(state.index) },
                size = if (narrow) 36.dp else 40.dp,
                shape = RoundedCornerShape(14.dp),
                containerColor = if (fav) colors.brand.copy(alpha = 0.16f) else colors.surfaceElevated,
                tint = if (fav) colors.brandSecondary else colors.textSecondary,
                borderColor = if (fav) colors.brandSecondary.copy(alpha = 0.5f) else colors.hairlineStrong,
            )
        }

        // 正在播出 / 回看卡
        Column(
            Modifier
                .fillMaxWidth()
                .padding(top = 10.dp)
                .clip(RoundedCornerShape(16.dp))
                .background(Brush.linearGradient(listOf(colors.surfaceElevated, colors.surface)))
                .border(1.dp, colors.hairline, RoundedCornerShape(16.dp))
                .padding(horizontal = if (narrow) 10.dp else 13.dp, vertical = if (narrow) 9.dp else 11.dp),
        ) {
            Row(verticalAlignment = Alignment.Top, horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                PlayerTag(program.tag, replay = program.isReplay, waiting = program.waiting)
                Text(
                    text = program.title,
                    color = colors.textPrimary,
                    fontSize = if (narrow) 13.5.sp else 15.5.sp,
                    lineHeight = if (narrow) 19.sp else 21.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
            }
            if (program.progress != null) {
                Spacer(Modifier.height(9.dp))
                PlayerReadOnlyProgress(program.progress, Modifier.fillMaxWidth())
                Spacer(Modifier.height(5.dp))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text(program.rangeText, fontFamily = FontFamily.Monospace, fontSize = 9.5.sp, color = colors.textSecondary)
                    Text(program.progressText, fontFamily = FontFamily.Monospace, fontSize = 9.5.sp, color = colors.textSecondary)
                }
            } else if (program.rangeText.isNotBlank()) {
                Spacer(Modifier.height(7.dp))
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text(
                        program.rangeText,
                        fontFamily = FontFamily.Monospace,
                        fontSize = 9.5.sp,
                        color = if (program.isReplay) colors.brandSecondary else colors.textSecondary,
                    )
                    if (program.progressText.isNotBlank()) {
                        Text(program.progressText, fontFamily = FontFamily.Monospace, fontSize = 9.5.sp, color = colors.brandSecondary)
                    }
                }
            }
            Spacer(Modifier.height(8.dp))
            Box(Modifier.fillMaxWidth().height(1.dp).background(colors.hairline))
            Spacer(Modifier.height(7.dp))
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                PlayerNextTag(program.nextTag)
                Text(
                    text = program.nextText,
                    color = colors.textSecondary,
                    fontSize = 10.5.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (program.isReplay) {
                    PlayerInlineLink("回到直播 →", onClick = actions.onGoLive)
                }
            }
        }

        // 操作块：换台 / 节目单 / 线路 / 设置
        Row(
            Modifier.fillMaxWidth().padding(top = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(if (narrow) 5.dp else 6.dp),
        ) {
            PlayerConsoleAction(
                icon = Icons.Default.GridView,
                title = "换台",
                subtitle = "${state.entries.size} 频道",
                primary = true,
                narrow = narrow,
                onClick = { actions.onOpenPanel(LivePlayerPanel.CHANNELS) },
                modifier = Modifier.weight(1.15f),
            )
            PlayerConsoleAction(
                icon = Icons.Default.DateRange,
                title = "节目单",
                subtitle = "7 天",
                narrow = narrow,
                onClick = { actions.onOpenPanel(LivePlayerPanel.EPG) },
                modifier = Modifier.weight(1f),
            )
            PlayerConsoleAction(
                icon = Icons.Default.SwapHoriz,
                title = "线路",
                subtitle = livePlayerSourceShort(state.sourceIndex, state.sourceCount),
                narrow = narrow,
                onClick = {
                    if (state.sourceCount > 1) actions.onPickLine((state.sourceIndex + 1) % state.sourceCount)
                    else actions.onPickLine(state.sourceIndex)
                },
                modifier = Modifier.weight(1f),
            )
            PlayerConsoleAction(
                icon = Icons.Default.Tune,
                title = "设置",
                subtitle = "直播",
                narrow = narrow,
                onClick = { actions.onOpenPanel(LivePlayerPanel.SETTINGS) },
                modifier = Modifier.weight(1f),
            )
        }

        // 同组频道
        Row(
            Modifier.fillMaxWidth().padding(top = 13.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text("同组频道", color = colors.textSecondary, fontSize = 10.5.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.width(4.dp))
            Text(entry?.group.orEmpty(), fontFamily = FontFamily.Monospace, fontSize = 8.5.sp, color = colors.brandSecondary, letterSpacing = 0.5.sp)
            Spacer(Modifier.weight(1f))
            PlayerInlineLink("全部 ${state.entries.size} →", onClick = { actions.onOpenPanel(LivePlayerPanel.CHANNELS) })
        }
        val groupEntries = state.entries.withIndex().filter { it.value.group == entry?.group }
        val railState = rememberLazyListState()
        LaunchedEffect(state.index, entry?.group) {
            val pos = groupEntries.indexOfFirst { it.index == state.index }
            if (pos >= 0) runCatching { railState.animateScrollToItem(pos) }
        }
        LazyRow(
            state = railState,
            horizontalArrangement = Arrangement.spacedBy(7.dp),
        ) {
            itemsIndexed(groupEntries, key = { _, item -> "${item.value.group}#${item.value.name}" }) { _, item ->
                val e = item.value
                val selected = item.index == state.index
                val shape = RoundedCornerShape(13.dp)
                Row(
                    modifier = Modifier
                        .width(if (narrow) 104.dp else 114.dp)
                        .clip(shape)
                        .background(
                            if (selected) Brush.linearGradient(listOf(colors.brand.copy(alpha = 0.16f), colors.surfaceElevated))
                            else Brush.linearGradient(listOf(colors.surface, colors.surface)),
                        )
                        .border(1.dp, if (selected) colors.brand.copy(alpha = 0.62f) else colors.hairline, shape)
                        .focusRing(shape, scaleOnFocus = false)
                        .clickableNoRipple { actions.onPickChannel(item.index) }
                        .padding(horizontal = 7.dp, vertical = 7.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    ChannelEmblem(spec = liveEmblemSpec(e.name, e.group), size = 28.dp)
                    Column(Modifier.weight(1f)) {
                        Text(
                            text = e.name,
                            color = colors.textPrimary,
                            fontSize = 10.sp,
                            fontWeight = FontWeight.Bold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            lineHeight = 13.sp,
                        )
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = "CH ${livePlayerChannelShort(item.index)}" + if (e.favoriteKey in state.favorites) " · ★" else "",
                            fontFamily = FontFamily.Monospace,
                            fontSize = 7.sp,
                            color = colors.textTertiary,
                            maxLines = 1,
                            letterSpacing = 0.3.sp,
                        )
                    }
                }
            }
        }

        // 今日节目单 · 接下来
        Row(
            Modifier.fillMaxWidth().padding(top = 11.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text("今日节目单", color = colors.textSecondary, fontSize = 10.5.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.width(4.dp))
            Text("接下来", fontFamily = FontFamily.Monospace, fontSize = 8.5.sp, color = colors.brandSecondary, letterSpacing = 0.5.sp)
            Spacer(Modifier.weight(1f))
            PlayerInlineLink("全部节目 →", onClick = { actions.onOpenPanel(LivePlayerPanel.EPG) })
        }
        if (state.upcoming.isEmpty()) {
            Box(
                Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(11.dp))
                    .background(colors.surface)
                    .border(1.dp, colors.hairline, RoundedCornerShape(11.dp))
                    .padding(vertical = 9.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = if (state.epgLoading) "正在加载节目单…" else "暂无后续节目预告 · 打开节目单查看",
                    color = colors.textTertiary,
                    fontSize = 9.5.sp,
                )
            }
        } else {
            Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
                state.upcoming.take(3).forEachIndexed { idx, item ->
                    val shape = RoundedCornerShape(11.dp)
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(shape)
                            .background(colors.surface)
                            .border(1.dp, colors.hairline, shape)
                            .focusRing(shape, scaleOnFocus = false)
                            .clickableNoRipple { actions.onOpenPanel(LivePlayerPanel.EPG) }
                            .padding(horizontal = 9.dp, vertical = 7.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Text(
                            formatEpgTime(item.startMs),
                            fontFamily = FontFamily.Monospace,
                            fontSize = 10.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = colors.brandSecondary,
                            modifier = Modifier.width(36.dp),
                        )
                        Text(
                            item.title,
                            color = colors.textSecondary,
                            fontSize = 10.5.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f),
                        )
                        Text(
                            if (idx == 0) "接下来" else "稍后",
                            fontFamily = FontFamily.Monospace,
                            fontSize = 7.sp,
                            color = if (idx == 0) colors.brandSecondary else colors.textTertiary,
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(if (idx == 0) colors.brandSoft else Color.Transparent)
                                .border(1.dp, if (idx == 0) colors.brand.copy(alpha = 0.28f) else colors.hairline, RoundedCornerShape(5.dp))
                                .padding(horizontal = 5.dp, vertical = 2.dp),
                        )
                    }
                }
            }
        }

        // 状态 / 源信息
        Spacer(Modifier.height(11.dp))
        val signal = livePlayerSignalText(state)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                Box(Modifier.size(5.dp).clip(CircleShape).background(signal.second))
                Text(signal.first, color = signal.second, fontSize = 8.5.sp, fontWeight = FontWeight.SemiBold)
            }
            if (state.showResolution) {
                state.resolutionText?.let { Text(it, fontFamily = FontFamily.Monospace, fontSize = 8.sp, color = colors.textTertiary) }
            }
            if (state.showSpeed) {
                state.speedText?.let { Text(it, fontFamily = FontFamily.Monospace, fontSize = 8.sp, color = colors.textTertiary) }
            }
            Text(
                text = "直播源 ${hostOf(state.source?.url.orEmpty()).ifBlank { "—" }} · ${state.sourceLabel}",
                fontFamily = FontFamily.Monospace,
                fontSize = 8.sp,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
        }
        Spacer(Modifier.height(7.dp))
        Row(verticalAlignment = Alignment.Top, horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            Box(Modifier.padding(top = 4.dp).size(3.dp).clip(CircleShape).background(colors.textTertiary.copy(alpha = 0.7f)))
            Text(
                "节目进度仅展示，直播不支持拖动 / 快进 · 往期节目请从「节目单」回看",
                color = colors.textTertiary.copy(alpha = 0.75f),
                fontSize = 8.sp,
                lineHeight = 12.sp,
            )
        }
    }
}

/* ===========================================================================
 * 电视 / 宽横屏：顶部 / 左右箭头 / 底部 / 自动收起
 * =========================================================================== */

@Composable
private fun LandscapeTopBar(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val entry = state.entry
    val spec = entry?.let { liveEmblemSpec(it.name, it.group) }
    Row(
        modifier = modifier.fillMaxWidth().padding(
            start = if (compact) 18.dp else 26.dp,
            end = if (compact) 18.dp else 26.dp,
            top = if (compact) 11.dp else 20.dp,
        ),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(if (compact) 8.dp else 11.dp),
    ) {
        LiveIconButton(
            icon = Icons.AutoMirrored.Filled.ArrowBack,
            contentDescription = "返回",
            onClick = actions.onBack,
            size = if (compact) 34.dp else 40.dp,
            shape = CircleShape,
            containerColor = GlassDark,
            tint = Color.White,
            borderColor = GlassBorder,
        )
        if (spec != null) ChannelEmblem(spec = spec, size = if (compact) 36.dp else 44.dp)
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(if (compact) 7.dp else 9.dp)) {
                Text(
                    text = entry?.name ?: "直播",
                    color = Color.White,
                    fontSize = if (compact) 20.sp else 26.sp,
                    lineHeight = if (compact) 24.sp else 31.sp,
                    fontWeight = FontWeight.ExtraBold,
                    letterSpacing = 0.3.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false),
                )
                PlayerPill(state.pillKind)
            }
            Spacer(Modifier.height(if (compact) 3.dp else 5.dp))
            Text(
                text = "CH ${livePlayerChannelShort(state.index)} · ${entry?.group.orEmpty()} · ${state.sourceLabel}" + if (state.program.isReplay) " · 回看" else "",
                color = Color.White.copy(alpha = 0.64f),
                fontFamily = FontFamily.Monospace,
                fontSize = if (compact) 8.sp else 9.5.sp,
                letterSpacing = 1.1.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (state.showResolution) state.resolutionText?.let { PlayerStatChip(text = it, dot = true, compact = compact) }
        if (state.showSpeed) state.speedText?.let { PlayerStatChip(text = it, dot = false, compact = compact) }
        if (state.showTime) {
            Column(horizontalAlignment = Alignment.End) {
                Text(
                    text = state.clock,
                    color = Color.White,
                    fontFamily = FontFamily.Monospace,
                    fontSize = if (compact) 15.sp else 18.sp,
                    fontWeight = FontWeight.SemiBold,
                    letterSpacing = 0.6.sp,
                )
                if (!compact) {
                    Text(
                        text = state.dateLabel,
                        color = Color.White.copy(alpha = 0.55f),
                        fontSize = 7.5.sp,
                        letterSpacing = 0.4.sp,
                    )
                }
            }
        }
        val fav = state.isFavorite
        LiveIconButton(
            icon = if (fav) Icons.Default.Star else Icons.Default.StarBorder,
            contentDescription = if (fav) "取消收藏 ${entry?.name.orEmpty()}" else "收藏 ${entry?.name.orEmpty()}",
            onClick = { actions.onToggleFavorite(state.index) },
            size = if (compact) 34.dp else 40.dp,
            shape = CircleShape,
            containerColor = if (fav) colors.brand.copy(alpha = 0.18f) else GlassDark,
            tint = if (fav) colors.brandSecondary else Color.White,
            borderColor = if (fav) colors.brandSecondary.copy(alpha = 0.55f) else GlassBorder,
        )
        LiveIconButton(
            icon = Icons.Default.Tune,
            contentDescription = "播放设置",
            onClick = { actions.onOpenPanel(LivePlayerPanel.SETTINGS) },
            size = if (compact) 34.dp else 40.dp,
            shape = CircleShape,
            containerColor = GlassDark,
            tint = Color.White,
            borderColor = GlassBorder,
        )
    }
}

@Composable
private fun BoxScope.LandscapeArrows(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
) {
    if (state.entries.size <= 1) return
    Column(
        modifier = Modifier.align(Alignment.CenterStart).padding(start = if (compact) 14.dp else 22.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        LandscapeArrowButton(
            icon = Icons.Default.ChevronLeft,
            label = "上一台",
            compact = compact,
            onClick = actions.onPrevChannel,
        )
        if (!compact) {
            Spacer(Modifier.height(5.dp))
            Text(
                text = "${livePlayerChannelShort(state.index)} / ${state.entries.size}",
                color = Color.White.copy(alpha = 0.68f),
                fontFamily = FontFamily.Monospace,
                fontSize = 8.sp,
            )
        }
    }
    Column(
        modifier = Modifier.align(Alignment.CenterEnd).padding(end = if (compact) 14.dp else 22.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        LandscapeArrowButton(
            icon = Icons.Default.ChevronRight,
            label = "下一台",
            compact = compact,
            onClick = actions.onNextChannel,
        )
    }
}

@Composable
private fun LandscapeArrowButton(
    icon: ImageVector,
    label: String,
    compact: Boolean,
    onClick: () -> Unit,
) {
    val shape = RoundedCornerShape(if (compact) 11.dp else 13.dp)
    Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Box(
            modifier = Modifier
                .size(if (compact) 34.dp else 42.dp)
                .clip(shape)
                .background(Color(0x59080A0F))
                .border(1.dp, Color.White.copy(alpha = 0.12f), shape)
                .focusRing(shape, scaleOnFocus = false)
                .clickableNoRipple(onClick),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = label, tint = Color.White.copy(alpha = 0.9f), modifier = Modifier.size(if (compact) 18.dp else 21.dp))
        }
        if (!compact) {
            Text(label, color = Color.White.copy(alpha = 0.55f), fontSize = 7.5.sp)
        }
    }
}

@Composable
private fun LandscapeBottomBar(
    state: LivePlayerUiState,
    actions: LivePlayerActions,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val program = state.program
    Row(
        modifier = modifier.fillMaxWidth().padding(
            start = if (compact) 18.dp else 26.dp,
            end = if (compact) 18.dp else 26.dp,
            bottom = if (compact) 10.dp else 17.dp,
        ),
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.spacedBy(if (compact) 12.dp else 20.dp),
    ) {
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.Top, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                PlayerTag(program.tag, replay = program.isReplay, waiting = program.waiting)
                Text(
                    text = program.title,
                    color = Color.White,
                    fontSize = if (compact) 17.sp else 22.sp,
                    lineHeight = if (compact) 22.sp else 28.sp,
                    fontWeight = FontWeight.ExtraBold,
                    letterSpacing = 0.2.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
            }
            if (program.progress != null) {
                Row(
                    Modifier.fillMaxWidth().padding(top = if (compact) 6.dp else 9.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text(program.startText, color = Color.White.copy(alpha = 0.72f), fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.5.sp else 9.5.sp)
                    PlayerReadOnlyProgress(program.progress, Modifier.weight(1f), big = true)
                    Text(program.endText, color = Color.White.copy(alpha = 0.72f), fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.5.sp else 9.5.sp)
                    Text(program.shortText, color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.sp else 9.sp, maxLines = 1)
                }
            } else if (program.isReplay) {
                Row(
                    Modifier.fillMaxWidth().padding(top = if (compact) 6.dp else 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text(program.rangeText, color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.5.sp else 9.5.sp)
                    Text(program.shortText, color = colors.brandSecondary, fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.sp else 9.sp)
                }
            } else if (program.rangeText.isNotBlank()) {
                Text(
                    program.rangeText,
                    color = colors.brandSecondary,
                    fontFamily = FontFamily.Monospace,
                    fontSize = if (compact) 8.5.sp else 9.5.sp,
                    modifier = Modifier.padding(top = if (compact) 6.dp else 8.dp),
                )
            }
            Row(
                Modifier.fillMaxWidth().padding(top = if (compact) 5.dp else 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                PlayerNextTag(program.nextTag)
                Text(
                    text = program.nextText,
                    color = Color.White.copy(alpha = 0.66f),
                    fontSize = if (compact) 9.sp else 10.5.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (program.isReplay) {
                    PlayerInlineLink("回到直播 →", onClick = actions.onGoLive)
                }
            }
        }
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(if (compact) 5.dp else 7.dp),
        ) {
            LandscapeActionButton(
                icon = Icons.Default.GridView,
                text = "频道列表",
                primary = true,
                compact = compact,
                onClick = { actions.onOpenPanel(LivePlayerPanel.CHANNELS) },
            )
            LandscapeActionButton(
                icon = Icons.Default.DateRange,
                text = "节目单",
                compact = compact,
                onClick = { actions.onOpenPanel(LivePlayerPanel.EPG) },
            )
            LandscapeActionButton(
                icon = Icons.Default.SwapHoriz,
                text = state.sourceLabel,
                compact = compact,
                onClick = {
                    if (state.sourceCount > 1) actions.onPickLine((state.sourceIndex + 1) % state.sourceCount)
                    else actions.onPickLine(state.sourceIndex)
                },
            )
            LandscapeActionButton(
                icon = if (state.paused) Icons.Default.PlayArrow else Icons.Default.Pause,
                text = if (state.paused) "继续" else "暂停",
                compact = compact,
                onClick = actions.onTogglePause,
            )
        }
    }
}

@Composable
private fun LandscapeActionButton(
    icon: ImageVector,
    text: String,
    compact: Boolean,
    onClick: () -> Unit,
    primary: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(if (compact) 9.dp else 11.dp)
    Row(
        modifier = Modifier
            .height(if (compact) 35.dp else 42.dp)
            .clip(shape)
            .then(
                if (primary) Modifier.background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)))
                else Modifier.background(Color(0x9E0C0E15)).border(1.dp, GlassBorder, shape),
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = if (compact) 8.dp else 11.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(if (compact) 5.dp else 6.dp),
    ) {
        Icon(
            icon,
            contentDescription = null,
            tint = if (primary) colors.onBrand else Color.White.copy(alpha = 0.92f),
            modifier = Modifier.size(if (compact) 13.dp else 15.dp),
        )
        Text(
            text = text,
            color = if (primary) colors.onBrand else Color.White,
            fontSize = if (compact) 10.sp else 11.5.sp,
            fontWeight = if (primary) FontWeight.ExtraBold else FontWeight.SemiBold,
            maxLines = 1,
        )
    }
}

/* ===========================================================================
 * 共享：直播状态 / 提示 / 进度 / 浮层
 * =========================================================================== */

@Composable
private fun PlayerPill(kind: LivePlayerPillKind, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    val live = kind == LivePlayerPillKind.LIVE
    val error = kind == LivePlayerPillKind.ERROR
    val bg = when {
        live -> colors.danger
        error -> colors.danger.copy(alpha = 0.2f)
        else -> colors.brandSecondary.copy(alpha = 0.16f)
    }
    val fg = when {
        live -> Color.White
        error -> Color(0xFFFFA3AB)
        else -> colors.brandSecondary
    }
    val shape = RoundedCornerShape(99.dp)
    Row(
        modifier = modifier
            .height(22.dp)
            .clip(shape)
            .background(bg)
            .then(
                if (live) Modifier else Modifier.border(1.dp, fg.copy(alpha = 0.36f), shape),
            )
            .padding(horizontal = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        if (live) {
            LivePulseDot(size = 5.dp, color = Color.White)
        } else {
            Box(Modifier.size(5.dp).clip(CircleShape).background(fg))
        }
        Text(
            text = livePlayerPillText(kind),
            color = fg,
            fontFamily = FontFamily.Monospace,
            fontSize = 8.5.sp,
            fontWeight = FontWeight.ExtraBold,
            letterSpacing = 0.6.sp,
            maxLines = 1,
        )
    }
}

@Composable
private fun PlayerTag(text: String, replay: Boolean, waiting: Boolean) {
    val colors = CatClaw.colors
    val accent = replay && !waiting
    val fg = if (accent) colors.brandSecondary else if (waiting) colors.textSecondary else colors.brandSecondary
    val bg = if (waiting) colors.surfaceElevated else colors.brand.copy(alpha = 0.13f)
    val border = if (waiting) colors.hairline else (if (accent) colors.brandSecondary.copy(alpha = 0.36f) else colors.brand.copy(alpha = 0.3f))
    Box(
        modifier = Modifier
            .padding(top = 1.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(bg)
            .border(1.dp, border, RoundedCornerShape(6.dp))
            .padding(horizontal = 6.dp, vertical = 3.dp),
    ) {
        Text(text, color = fg, fontSize = 8.5.sp, fontWeight = FontWeight.Bold, maxLines = 1, letterSpacing = 0.2.sp)
    }
}

@Composable
private fun PlayerNextTag(text: String) {
    val colors = CatClaw.colors
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(5.dp))
            .background(Color.White.copy(alpha = 0.045f))
            .border(1.dp, colors.hairline, RoundedCornerShape(5.dp))
            .padding(horizontal = 5.dp, vertical = 2.dp),
    ) {
        Text(text, color = colors.textTertiary, fontFamily = FontFamily.Monospace, fontSize = 7.5.sp, maxLines = 1)
    }
}

@Composable
private fun PlayerInlineLink(text: String, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(7.dp)
    Text(
        text = text,
        color = colors.brandSecondary,
        fontSize = 9.5.sp,
        fontWeight = FontWeight.Bold,
        maxLines = 1,
        modifier = modifier
            .clip(shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 3.dp, vertical = 2.dp),
    )
}

@Composable
private fun PlayerStaticChip(text: String, modifier: Modifier = Modifier) {
    val shape = RoundedCornerShape(99.dp)
    Box(
        modifier = modifier
            .height(27.dp)
            .clip(shape)
            .background(Color(0x8C080A0F))
            .border(1.dp, GlassBorder, shape)
            .padding(horizontal = 8.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, color = Color.White, fontSize = 8.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
private fun PlayerGlassChip(
    icon: ImageVector,
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val shape = RoundedCornerShape(99.dp)
    Row(
        modifier = modifier
            .height(27.dp)
            .clip(shape)
            .background(Color(0x8C080A0F))
            .border(1.dp, GlassBorder, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Icon(icon, contentDescription = null, tint = Color.White, modifier = Modifier.size(11.dp))
        Text(text, color = Color.White, fontSize = 9.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
private fun PlayerStatChip(text: String, dot: Boolean, compact: Boolean) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(8.dp)
    Row(
        modifier = Modifier
            .height(if (compact) 23.dp else 26.dp)
            .clip(shape)
            .background(Color(0x6B080A0F))
            .border(1.dp, Color.White.copy(alpha = 0.12f), shape)
            .padding(horizontal = if (compact) 7.dp else 9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        if (dot) Box(Modifier.size(5.dp).clip(CircleShape).background(colors.success))
        Text(text, color = Color.White.copy(alpha = 0.82f), fontFamily = FontFamily.Monospace, fontSize = if (compact) 8.sp else 9.sp, maxLines = 1)
    }
}

/**
 * 只读节目进度：轨道 + 15 分钟刻度 + 橙色已播填充 + 「现在」小白点。
 * 不是 slider —— 没有拖动交互，也没有语义上的可调节节点。
 */
@Composable
internal fun PlayerReadOnlyProgress(
    progress: Float,
    modifier: Modifier = Modifier,
    big: Boolean = false,
) {
    val colors = CatClaw.colors
    val height = if (big) 5.dp else 4.dp
    Canvas(
        modifier = modifier
            .height(height)
            .semantics { contentDescription = "节目进度，仅展示，不可拖动" },
    ) {
        val h = size.height
        val r = h / 2f
        val radius = CornerRadius(r, r)
        drawRoundRect(color = Color.White.copy(alpha = 0.10f), cornerRadius = radius)
        // 刻度：每 24dp 一格（电视 / 竖屏统一）
        var x = 24.dp.toPx()
        while (x < size.width - 2.dp.toPx()) {
            drawLine(
                color = Color.White.copy(alpha = 0.15f),
                start = Offset(x, 0f),
                end = Offset(x, h),
                strokeWidth = 1.dp.toPx(),
            )
            x += 24.dp.toPx()
        }
        val dotR = if (big) 5.dp.toPx() else 4.dp.toPx()
        val w = (size.width * progress.coerceIn(0f, 1f)).coerceAtLeast(if (progress > 0f) 2.dp.toPx() else 0f)
        if (w > 0f) {
            drawRoundRect(
                brush = Brush.horizontalGradient(listOf(colors.brand, colors.brandSecondary)),
                size = Size(w, h),
                cornerRadius = radius,
            )
        }
        val cx = (size.width * progress.coerceIn(0f, 1f)).coerceIn(dotR, (size.width - dotR).coerceAtLeast(dotR))
        // 光晕 + 白点：仅表示「现在」，不可拖动
        drawCircle(color = colors.brand.copy(alpha = 0.28f), radius = dotR + 3.dp.toPx(), center = Offset(cx, r))
        drawCircle(color = Color.White, radius = dotR, center = Offset(cx, r))
    }
}

/** 竖屏控制台 / 电视叠加的操作块 */
@Composable
private fun PlayerConsoleAction(
    icon: ImageVector,
    title: String,
    subtitle: String,
    onClick: () -> Unit,
    narrow: Boolean,
    modifier: Modifier = Modifier,
    primary: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(if (narrow) 11.dp else 14.dp)
    Row(
        modifier = modifier
            .height(if (narrow) 50.dp else 56.dp)
            .clip(shape)
            .then(
                if (primary) Modifier.background(Brush.linearGradient(listOf(colors.brand, colors.brandSecondary)))
                else Modifier.background(colors.surface).border(1.dp, colors.hairline, shape),
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = if (narrow) 6.dp else 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(if (narrow) 4.dp else 6.dp),
    ) {
        Icon(
            icon,
            contentDescription = null,
            tint = if (primary) colors.onBrand else colors.textSecondary,
            modifier = Modifier.size(if (narrow) 14.dp else 16.dp),
        )
        Column(Modifier.weight(1f)) {
            Text(
                text = title,
                color = if (primary) colors.onBrand else colors.textPrimary,
                fontSize = if (narrow) 10.sp else 11.5.sp,
                fontWeight = FontWeight.Bold,
                maxLines = 1,
                lineHeight = 13.sp,
            )
            Spacer(Modifier.height(1.dp))
            Text(
                text = subtitle,
                color = if (primary) colors.onBrand.copy(alpha = 0.68f) else colors.textTertiary,
                fontFamily = FontFamily.Monospace,
                fontSize = if (narrow) 7.sp else 8.sp,
                maxLines = 1,
                lineHeight = 9.sp,
            )
        }
    }
}

/* ---------- 状态浮层（竖屏视频区 / 横屏整屏共用） ---------- */

@Composable
private fun livePlayerSignalText(state: LivePlayerUiState): Pair<String, Color> {
    val colors = CatClaw.colors
    return when {
        state.error != null -> "信号中断" to colors.danger
        state.paused -> "已暂停" to colors.brandSecondary
        state.buffering -> "缓冲中…" to colors.brandSecondary
        state.program.isReplay -> "回看画面" to colors.brandSecondary
        else -> "信号稳定" to colors.success
    }
}

@Composable
private fun PlayerPausedOverlay(
    compact: Boolean,
    channelName: String,
    onResume: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Box(
        modifier = modifier
            .background(Color(0xB804060A)),
        contentAlignment = Alignment.Center,
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Box(
                Modifier
                    .size(if (compact) 44.dp else 64.dp)
                    .clip(CircleShape)
                    .background(Color.White.copy(alpha = 0.09f))
                    .border(1.dp, Color.White.copy(alpha = 0.18f), CircleShape),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    Icons.Default.Pause,
                    contentDescription = null,
                    tint = Color.White,
                    modifier = Modifier.size(if (compact) 20.dp else 28.dp),
                )
            }
            Spacer(Modifier.height(if (compact) 5.dp else 9.dp))
            Text("已暂停直播", color = Color.White, fontSize = if (compact) 16.sp else 25.sp, fontWeight = FontWeight.ExtraBold, letterSpacing = 0.3.sp)
            Spacer(Modifier.height(3.dp))
            Text(
                text = if (channelName.isBlank()) {
                    "双击画面或点下方按钮继续 · 继续后从当前直播位置接着看"
                } else {
                    "$channelName · 双击画面或点下方按钮继续 · 继续后从当前直播位置接着看"
                },
                color = colors.textSecondary,
                fontSize = if (compact) 9.5.sp else 12.sp,
                lineHeight = if (compact) 14.sp else 18.sp,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.widthIn(max = if (compact) 270.dp else 460.dp),
            )
            Spacer(Modifier.height(if (compact) 7.dp else 12.dp))
            PlayerOverlayButton(text = "继续播放", primary = true, onClick = onResume, compact = compact)
        }
    }
}

@Composable
private fun PlayerBufferingOverlay(
    compact: Boolean,
    sourceLabel: String,
    timeoutSeconds: Int,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Box(
        modifier = modifier.background(Color(0xA804060A)),
        contentAlignment = Alignment.Center,
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            CircularProgressIndicator(
                color = colors.brandSecondary,
                strokeWidth = if (compact) 2.5.dp else 3.dp,
                modifier = Modifier.size(if (compact) 26.dp else 36.dp),
            )
            Spacer(Modifier.height(if (compact) 6.dp else 10.dp))
            Text("正在缓冲直播信号…", color = Color.White, fontSize = if (compact) 16.sp else 25.sp, fontWeight = FontWeight.ExtraBold)
            Spacer(Modifier.height(3.dp))
            Text(
                text = "$sourceLabel · 正在连接 · 超时 $timeoutSeconds 秒自动换源",
                color = colors.textSecondary,
                fontSize = if (compact) 9.5.sp else 12.sp,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun PlayerErrorOverlay(
    compact: Boolean,
    error: String,
    sourceLabel: String,
    canSwitchLine: Boolean,
    canPrev: Boolean,
    onRetry: () -> Unit,
    onSwitchLine: () -> Unit,
    onPrevChannel: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val retryFocus = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        kotlinx.coroutines.delay(90)
        runCatching { retryFocus.requestFocus() }
    }
    Box(
        modifier = modifier
            .background(Color(0xB804060A))
            .pointerInput(Unit) { detectTapGestures { } },
        contentAlignment = Alignment.Center,
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.padding(horizontal = 18.dp)) {
            Box(
                Modifier
                    .size(if (compact) 44.dp else 64.dp)
                    .clip(CircleShape)
                    .background(colors.danger.copy(alpha = 0.12f))
                    .border(1.dp, colors.danger.copy(alpha = 0.34f), CircleShape),
                contentAlignment = Alignment.Center,
            ) {
                Icon(Icons.Default.Warning, contentDescription = null, tint = Color(0xFFFF8A94), modifier = Modifier.size(if (compact) 22.dp else 28.dp))
            }
            Spacer(Modifier.height(if (compact) 5.dp else 9.dp))
            Text("直播流播放失败", color = Color.White, fontSize = if (compact) 16.sp else 25.sp, fontWeight = FontWeight.ExtraBold)
            Spacer(Modifier.height(3.dp))
            Text(
                text = "$sourceLabel · $error",
                color = colors.textSecondary,
                fontSize = if (compact) 9.5.sp else 12.sp,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            Spacer(Modifier.height(if (compact) 8.dp else 13.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(if (compact) 6.dp else 8.dp), verticalAlignment = Alignment.CenterVertically) {
                PlayerOverlayButton(
                    text = "重试",
                    primary = true,
                    onClick = onRetry,
                    compact = compact,
                    modifier = Modifier.focusRequester(retryFocus),
                )
                if (canSwitchLine) {
                    PlayerOverlayButton(text = "切换线路", onClick = onSwitchLine, compact = compact)
                }
                if (canPrev) {
                    PlayerOverlayButton(text = "上一个频道", onClick = onPrevChannel, compact = compact)
                }
            }
        }
    }
}

@Composable
private fun PlayerOverlayButton(
    text: String,
    onClick: () -> Unit,
    compact: Boolean,
    modifier: Modifier = Modifier,
    primary: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(if (compact) 10.dp else 12.dp)
    Box(
        modifier = modifier
            .height(if (compact) 32.dp else 42.dp)
            .clip(shape)
            .then(
                if (primary) Modifier.background(Brush.linearGradient(listOf(colors.brand, colors.brandSecondary)))
                else Modifier.background(Color(0xCC12151E)).border(1.dp, colors.hairlineStrong, shape),
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick)
            .padding(horizontal = if (compact) 13.dp else 18.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = text,
            color = if (primary) colors.onBrand else colors.textPrimary,
            fontSize = if (compact) 11.sp else 13.sp,
            fontWeight = if (primary) FontWeight.ExtraBold else FontWeight.SemiBold,
            maxLines = 1,
        )
    }
}

@Composable
private fun PlayerZapHud(
    entry: LiveEntry,
    channelNo: String,
    title: String,
    compact: Boolean,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(if (compact) 13.dp else 16.dp)
    Row(
        modifier = modifier
            .width(if (compact) 300.dp else 370.dp)
            .clip(shape)
            .background(Color(0xD40A0D14))
            .border(1.dp, GlassBorder, shape)
            .padding(horizontal = if (compact) 10.dp else 14.dp, vertical = if (compact) 9.dp else 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(if (compact) 9.dp else 12.dp),
    ) {
        ChannelEmblem(spec = liveEmblemSpec(entry.name, entry.group), size = if (compact) 42.dp else 56.dp, large = !compact)
        Column(Modifier.weight(1f)) {
            Text(
                text = "$channelNo · ${entry.group}",
                color = colors.brandSecondary,
                fontFamily = FontFamily.Monospace,
                fontSize = 7.5.sp,
            )
            Text(entry.name, color = Color.White, fontSize = if (compact) 16.sp else 20.sp, fontWeight = FontWeight.ExtraBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(title, color = colors.textSecondary, fontSize = if (compact) 9.5.sp else 10.5.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

@Composable
private fun PlayerNumberOverlay(state: LivePlayerUiState, compact: Boolean, modifier: Modifier = Modifier) {
    if (state.numberBuffer.isEmpty()) return
    val colors = CatClaw.colors
    val n = state.numberBuffer.toIntOrNull()
    val target = n?.let { state.entries.getOrNull(it - 1) }
    val shape = RoundedCornerShape(if (compact) 13.dp else 15.dp)
    Column(
        modifier = modifier
            .padding(top = if (compact) 58.dp else 86.dp, end = if (compact) 18.dp else 30.dp)
            .widthIn(min = 140.dp)
            .clip(shape)
            .background(Color(0xDB080A10))
            .border(1.dp, GlassBorder, shape)
            .padding(horizontal = if (compact) 12.dp else 16.dp, vertical = if (compact) 8.dp else 11.dp),
        horizontalAlignment = Alignment.End,
    ) {
        Text(
            text = state.numberBuffer,
            color = if (target != null) colors.brandSecondary else Color(0xFFFF8A94),
            fontFamily = FontFamily.Monospace,
            fontSize = if (compact) 27.sp else 36.sp,
            fontWeight = FontWeight.Bold,
            letterSpacing = 2.sp,
            lineHeight = if (compact) 30.sp else 38.sp,
        )
        Text(
            text = target?.let { "→ ${it.name}" } ?: "无此频道",
            color = Color.White.copy(alpha = 0.78f),
            fontSize = if (compact) 9.sp else 10.5.sp,
            maxLines = 1,
        )
    }
}

@Composable
private fun PlayerToast(
    state: LivePlayerUiState,
    landscape: Boolean,
    bottom: Dp,
    modifier: Modifier = Modifier,
) {
    val text = state.toast ?: return
    Box(modifier.padding(bottom = bottom, start = 16.dp, end = 16.dp)) {
        Box(
            Modifier
                .clip(RoundedCornerShape(99.dp))
                .background(Color(0xF21B2030))
                .border(1.dp, Color.White.copy(alpha = 0.14f), RoundedCornerShape(99.dp))
                .padding(horizontal = if (landscape) 14.dp else 15.dp, vertical = if (landscape) 8.dp else 9.dp),
        ) {
            Text(
                text = text,
                color = Color.White,
                fontSize = if (landscape) 11.sp else 11.5.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}
