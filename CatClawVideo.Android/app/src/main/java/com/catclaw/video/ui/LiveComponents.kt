package com.catclaw.video.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.VolumeOff
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.StarBorder
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ListSkeleton
import com.catclaw.video.ui.components.SecondaryButton
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.components.skeleton
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Locale

/**
 * 直播页改版 · 共用视觉件。
 *
 * <p>设计对照：prototype/live-redesign/index.html（ON AIR 直播台）。
 * 结构沿用现有 CatClaw 设计令牌；频道主题色只服务「ident 舞台」与文字徽标，
 * 主 CTA / 选中态仍走品牌色（可随设置里的主题色切换）。</p>
 */

/* ---------------------------------------------------------------------------
 * 频道主题色：与 LiveVisuals.kt 的 toneIndex 一一对应
 * ------------------------------------------------------------------------- */

internal val liveTonePalette: List<Pair<Color, Color>> = listOf(
    Color(0xFFE2323C) to Color(0xFF5A0B12), // 0 央视红
    Color(0xFFFF6B35) to Color(0xFF8C2A08), // 1 橙
    Color(0xFF3B82F6) to Color(0xFF132A66), // 2 蓝
    Color(0xFF6366F1) to Color(0xFF221C6B), // 3 靛
    Color(0xFF8B5CF6) to Color(0xFF351D7A), // 4 紫
    Color(0xFF0EA5A4) to Color(0xFF064744), // 5 青
    Color(0xFFEC4899) to Color(0xFF71103C), // 6 玫
    Color(0xFFF59E0B) to Color(0xFF7A4A05), // 7 琥珀
    Color(0xFF10B981) to Color(0xFF064D33), // 8 翠绿
    Color(0xFF06B6D4) to Color(0xFF083F52), // 9 湖蓝
    Color(0xFF4F7DF3) to Color(0xFF13255F), // 10 宝蓝
    Color(0xFFD7263D) to Color(0xFF5F0A12), // 11 绯红
    Color(0xFF5B6CFF) to Color(0xFF1B2266), // 12 电光蓝
    Color(0xFF2F9BE0) to Color(0xFF0C3C63), // 13 天蓝
    Color(0xFFE07A5F) to Color(0xFF5F250F), // 14 铜橙
    Color(0xFF64748B) to Color(0xFF1E293B), // 15 岩灰
)

internal fun liveToneAt(index: Int): Pair<Color, Color> =
    liveTonePalette[index.coerceIn(liveTonePalette.indices)]

/** 频道文字徽标：CCTV / 湖南 / CGTN… 用渐变小方块代替会被拉糊的网图台标。 */
@Composable
internal fun ChannelEmblem(
    spec: LiveEmblemSpec,
    size: Dp,
    modifier: Modifier = Modifier,
    large: Boolean = false,
) {
    val tone = liveToneAt(spec.toneIndex)
    val shape = RoundedCornerShape(size * 0.30f)
    val numeric = spec.top != null && spec.main.all { it.isDigit() || it == '+' || it == 'K' }
    val mainSize = when {
        numeric && spec.main.length == 1 -> if (large) 29.sp else 19.sp
        numeric -> if (large) 23.sp else 15.sp
        spec.main.length == 1 -> if (large) 28.sp else 19.sp
        spec.main.length == 2 -> if (large) 17.sp else 12.5.sp
        else -> if (large) 12.sp else 9.sp
    }
    Box(
        modifier = modifier
            .size(size)
            .clip(shape)
            .background(Brush.linearGradient(listOf(tone.first, tone.second)))
            .border(1.dp, Color.White.copy(alpha = 0.18f), shape),
        contentAlignment = Alignment.Center,
    ) {
        // 顶部高光
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .fillMaxHeight(0.55f)
                .align(Alignment.TopCenter)
                .background(
                    Brush.verticalGradient(
                        listOf(Color.White.copy(alpha = 0.22f), Color.Transparent),
                    )
                ),
        )
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            if (!spec.top.isNullOrBlank()) {
                Text(
                    text = spec.top,
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.Bold,
                        fontSize = if (large) 7.5.sp else 5.5.sp,
                        lineHeight = if (large) 8.sp else 6.sp,
                        letterSpacing = 0.3.sp,
                    ),
                    color = Color.White.copy(alpha = 0.88f),
                    maxLines = 1,
                )
            }
            Text(
                text = spec.main,
                style = MaterialTheme.typography.labelLarge.copy(
                    fontWeight = FontWeight.ExtraBold,
                    fontSize = mainSize,
                    lineHeight = mainSize * 1.05f,
                    letterSpacing = if (numeric) (-0.4).sp else 0.2.sp,
                ),
                color = Color.White,
                maxLines = 1,
                softWrap = false,
            )
        }
    }
}

/* ---------------------------------------------------------------------------
 * 小零件
 * ------------------------------------------------------------------------- */

/** 会呼吸的红点（页面里的 LIVE 标记）。 */
@Composable
internal fun LivePulseDot(size: Dp = 5.dp, color: Color = CatClaw.colors.danger) {
    val transition = rememberInfiniteTransition(label = "live-dot")
    val alpha by transition.animateFloat(
        initialValue = 1f,
        targetValue = 0.32f,
        animationSpec = infiniteRepeatable(tween(900), RepeatMode.Reverse),
        label = "live-dot-alpha",
    )
    Box(
        modifier = Modifier
            .size(size)
            .clip(CircleShape)
            .background(color.copy(alpha = alpha)),
    )
}

/** 直播角标（LIVE / HD）。 */
@Composable
internal fun LiveBadgePill() {
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(6.dp))
            .background(CatClaw.colors.danger)
            .padding(horizontal = 8.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Box(
            modifier = Modifier
                .size(5.dp)
                .clip(CircleShape)
                .background(Color.White),
        )
        Text(
            text = "LIVE",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.ExtraBold,
                fontSize = 9.sp,
                letterSpacing = 0.9.sp,
            ),
            color = Color.White,
        )
    }
}

@Composable
internal fun HdChip() {
    Box(
        modifier = Modifier
            .height(20.dp)
            .clip(RoundedCornerShape(5.dp))
            .background(Color.White.copy(alpha = 0.12f))
            .border(1.dp, Color.White.copy(alpha = 0.14f), RoundedCornerShape(5.dp))
            .padding(horizontal = 6.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = "HD",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold,
                fontSize = 8.5.sp,
                letterSpacing = 0.8.sp,
            ),
            color = Color.White.copy(alpha = 0.84f),
        )
    }
}

/** 舞台正在静音预览当前直播时的角标。 */
@Composable
private fun PreviewMutedChip() {
    Row(
        modifier = Modifier
            .height(20.dp)
            .clip(RoundedCornerShape(5.dp))
            .background(Color(0x73080A0F))
            .border(1.dp, Color.White.copy(alpha = 0.16f), RoundedCornerShape(5.dp))
            .padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        Icon(
            imageVector = Icons.AutoMirrored.Filled.VolumeOff,
            contentDescription = null,
            tint = Color.White.copy(alpha = 0.86f),
            modifier = Modifier.size(10.dp),
        )
        Text(
            text = "静音预览",
            style = MaterialTheme.typography.labelSmall.copy(fontSize = 8.5.sp),
            color = Color.White.copy(alpha = 0.86f),
            maxLines = 1,
        )
    }
}

@Composable
internal fun LiveIconButton(
    icon: ImageVector,
    contentDescription: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    size: Dp = 34.dp,
    shape: androidx.compose.ui.graphics.Shape = RoundedCornerShape(11.dp),
    containerColor: Color = CatClaw.colors.surfaceElevated,
    tint: Color = CatClaw.colors.textPrimary,
    borderColor: Color = CatClaw.colors.hairlineStrong,
) {
    Box(
        modifier = modifier
            .size(size)
            .clip(shape)
            .background(containerColor)
            .border(1.dp, borderColor, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = icon,
            contentDescription = contentDescription,
            tint = tint,
            modifier = Modifier.size(size * 0.47f),
        )
    }
}

/** 品牌渐变进度条。 */
@Composable
internal fun LiveProgressBar(
    progress: Float,
    modifier: Modifier = Modifier,
    height: Dp = 3.dp,
    trackColor: Color = Color.White.copy(alpha = 0.20f),
) {
    val colors = CatClaw.colors
    Box(
        modifier = modifier
            .height(height)
            .clip(RoundedCornerShape(Radius.pill))
            .background(trackColor),
    ) {
        Box(
            modifier = Modifier
                .fillMaxHeight()
                .fillMaxWidth(progress.coerceIn(0f, 1f))
                .clip(RoundedCornerShape(Radius.pill))
                .background(Brush.horizontalGradient(listOf(colors.brand, colors.brandSecondary))),
        )
    }
}

/* ---------------------------------------------------------------------------
 * 直播舞台
 * ------------------------------------------------------------------------- */

/**
 * 频道「ident」背景：频道主色径向光 + 斜向扫光 + 极淡网格 + 暗角。
 * 所有绘制都在 drawBehind 里完成，扫光进度用 State 在绘制阶段读取，不会每帧重组。
 */
private fun DrawScope.drawLiveIdent(
    toneA: Color,
    toneB: Color,
    sweep: Float,
    surfaceElevated: Color,
    surface: Color,
    background: Color,
) {
    val w = size.width
    val h = size.height
    val diag = maxOf(w, h)
    drawRect(
        Brush.linearGradient(
            colors = listOf(surfaceElevated, surface, background),
            start = Offset.Zero,
            end = Offset(w, h),
        )
    )
    drawRect(
        Brush.radialGradient(
            colors = listOf(toneA.copy(alpha = 0.92f), toneA.copy(alpha = 0.30f), Color.Transparent),
            center = Offset(w * 0.82f, -h * 0.14f),
            radius = diag * 1.15f,
        )
    )
    drawRect(
        Brush.radialGradient(
            colors = listOf(toneB.copy(alpha = 0.95f), Color.Transparent),
            center = Offset(w * 0.06f, h * 1.12f),
            radius = diag * 1.15f,
        )
    )
    // 斜向扫光：10 秒一轮，像频道包装里的流光
    val band = w * 0.32f
    val x = -band + (w + band * 2f) * sweep
    drawRect(
        Brush.linearGradient(
            colors = listOf(Color.Transparent, Color.White.copy(alpha = 0.10f), Color.Transparent),
            start = Offset(x, 0f),
            end = Offset(x + band, h),
        )
    )
    // 网格：极淡，只做质感
    val step = 46.dp.toPx()
    val line = Color.White.copy(alpha = 0.045f)
    var gx = 0f
    while (gx <= w) {
        drawLine(line, Offset(gx, 0f), Offset(gx, h), strokeWidth = 1f)
        gx += step
    }
    var gy = 0f
    while (gy <= h) {
        drawLine(line, Offset(0f, gy), Offset(w, gy), strokeWidth = 1f)
        gy += step
    }
    // 暗角
    drawRect(
        Brush.radialGradient(
            colors = listOf(Color.Transparent, Color.Black.copy(alpha = 0.62f)),
            center = Offset(w * 0.5f, h * 0.4f),
            radius = diag * 0.78f,
        )
    )
}

/**
 * 直播舞台：竖屏与电视共用，只靠外部传入的尺寸自适应。
 *
 * <p>内容分三层：顶部 LIVE/HD/收藏；中部频道徽标 + 频道名 + 台号；底部正在播出 /
 * 进度 / 接下来。整块可点 → 直接起播；右上角星标单独可点。</p>
 */
@Composable
internal fun LiveStage(
    channel: LiveChannel,
    channelNumber: Int,
    epg: List<EpgItem>,
    epgLoading: Boolean,
    favorite: Boolean,
    onPlay: () -> Unit,
    onToggleFavorite: () -> Unit,
    modifier: Modifier = Modifier,
    preview: LiveStagePreview? = null,
) {
    val colors = CatClaw.colors
    val latestOnPlay by rememberUpdatedState(onPlay)
    val videoReady = preview?.ready == true
    val spec = remember(channel.name, channel.group) { liveEmblemSpec(channel.name, channel.group) }
    val tone = liveToneAt(spec.toneIndex)
    val toneA by animateColorAsState(tone.first, tween(260), label = "live-stage-a")
    val toneB by animateColorAsState(tone.second, tween(260), label = "live-stage-b")
    val nowMs = remember(epg) { System.currentTimeMillis() }
    val nowNext = remember(epg, nowMs) { liveNowNext(epg, nowMs) }
    val current = nowNext.current
    val next = nowNext.next

    val sweep = rememberInfiniteTransition(label = "live-ident").animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(9000, easing = LinearEasing)),
        label = "live-ident-sweep",
    )

    val shape = RoundedCornerShape(22.dp)
    BoxWithConstraints(
        modifier = modifier
            .clip(shape)
            .background(colors.background)
            .border(1.dp, colors.hairlineStrong, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickableNoRipple(onPlay),
    ) {
        // 两档收紧：小舞台（小屏手机 / 800dp 电视中栏）用紧凑尺寸，极窄舞台再收一档，
        // 保证「台标 + 频道名 + 台号」在 170~190dp 高的画面里也不会和上下叠层打架。
        val tiny = maxHeight < 190.dp || maxWidth < 300.dp
        val compact = maxWidth < 330.dp || maxHeight < 208.dp
        val emblemSize = when {
            tiny -> 34.dp
            compact -> 40.dp
            maxHeight >= 280.dp -> 66.dp
            else -> 54.dp
        }
        // 舞台高度固定（保持 16:10 画面），系统字体放到超大时只允许有限放大，
        // 避免频道名 / 正在播出把布局顶出画面（页面其它文字仍跟随系统字号）。
        val density = LocalDensity.current
        val stageDensity = remember(density.density, density.fontScale) {
            Density(density.density, density.fontScale.coerceAtMost(1.3f))
        }

        // 0) 静音预览画面：在频道 ident 底下；第一帧出来前被 ident 完全盖住。
        if (preview != null) {
            LivePreviewVideo(preview, Modifier.matchParentSize().clip(shape))
        }
        // 1) ident 背景（预览第一帧出来之前、或没有预览时显示）
        if (!videoReady) {
        Box(
            modifier = Modifier
                .matchParentSize()
                .drawBehind {
                    drawLiveIdent(
                        toneA = toneA,
                        toneB = toneB,
                        sweep = sweep.value,
                        surfaceElevated = colors.surfaceElevated,
                        surface = colors.surface,
                        background = colors.background,
                    )
                }
        )
        // 2) 频道主字做超大 ghost
        val ghostFactor = when {
            spec.main.length >= 3 -> 0.46f
            spec.main.length == 2 && !spec.main.all { it.isDigit() || it == '+' } -> 0.70f
            else -> 0.74f
        }
        Text(
            text = spec.main,
            modifier = Modifier
                .align(Alignment.BottomEnd)
                .offset(x = 16.dp, y = 14.dp),
            style = MaterialTheme.typography.displaySmall.copy(
                fontWeight = FontWeight.Black,
                fontSize = (maxHeight.value * ghostFactor).sp,
                lineHeight = (maxHeight.value * ghostFactor * 0.82f).sp,
                letterSpacing = (-6).sp,
            ),
            color = Color.White.copy(alpha = 0.075f),
            maxLines = 1,
            softWrap = false,
        )
        }
        // 3) 底部压暗，保证叠字可读
        Box(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .fillMaxHeight(0.58f)
                .background(
                    Brush.verticalGradient(
                        listOf(
                            Color.Transparent,
                            colors.background.copy(alpha = 0.56f),
                            colors.background.copy(alpha = 0.94f),
                        )
                    )
                ),
        )
        // 预览画面就绪后顶部补一层压暗，保证 LIVE / 频道名 / 静音预览 / 收藏叠字可读。
        if (videoReady) {
            Box(
                modifier = Modifier
                    .align(Alignment.TopCenter)
                    .fillMaxWidth()
                    .fillMaxHeight(0.34f)
                    .background(
                        Brush.verticalGradient(
                            listOf(
                                colors.background.copy(alpha = 0.72f),
                                Color.Transparent,
                            )
                        )
                    ),
            )
        }
        // 预览画面之上的通用点击层：AndroidView 不抢触摸，单击舞台任意非按钮处仍可直接进播放页。
        if (preview != null) {
            Box(
                Modifier
                    .matchParentSize()
                    .pointerInput(Unit) { detectTapGestures { latestOnPlay() } },
            )
        }
        // 4) 内容
        CompositionLocalProvider(LocalDensity provides stageDensity) {
        Column(modifier = Modifier.fillMaxSize()) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(start = 13.dp, end = 12.dp, top = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                LiveBadgePill()
                HdChip()
                if (videoReady) {
                    Text(
                        text = channel.name,
                        style = MaterialTheme.typography.labelMedium.copy(
                            fontWeight = FontWeight.Bold,
                            fontSize = 11.sp,
                        ),
                        color = Color.White,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f).padding(start = 2.dp),
                    )
                    PreviewMutedChip()
                } else {
                    Spacer(Modifier.weight(1f))
                }
                // 收藏（玻璃圆钮）
                Box(
                    modifier = Modifier
                        .size(32.dp)
                        .clip(CircleShape)
                        .background(colors.scrim.copy(alpha = 0.46f))
                        .border(1.dp, Color.White.copy(alpha = if (favorite) 0.5f else 0.16f), CircleShape)
                        .focusRing(CircleShape, scaleOnFocus = false)
                        .clickableNoRipple(onToggleFavorite),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = if (favorite) Icons.Default.Star else Icons.Default.StarBorder,
                        contentDescription = if (favorite) "取消收藏 ${channel.name}" else "收藏 ${channel.name}",
                        tint = if (favorite) colors.brandSecondary else Color.White,
                        modifier = Modifier.size(16.dp),
                    )
                }
            }

            // 中部：徽标 + 频道名 + 台号
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
                    .padding(top = if (compact) 2.dp else 4.dp),
                contentAlignment = Alignment.Center,
            ) {
                if (!videoReady) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    ChannelEmblem(spec = spec, size = emblemSize, large = true)
                    Spacer(Modifier.height(if (tiny) 3.dp else if (compact) 5.dp else 6.dp))
                    Text(
                        text = channel.name,
                        style = MaterialTheme.typography.titleLarge.copy(
                            fontWeight = FontWeight.ExtraBold,
                            fontSize = if (tiny) 15.sp else if (compact) 16.sp else 20.sp,
                            lineHeight = if (tiny) 18.sp else if (compact) 20.sp else 24.sp,
                            letterSpacing = 0.2.sp,
                        ),
                        color = Color.White,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(horizontal = 16.dp),
                    )
                    Spacer(Modifier.height(if (compact) 1.dp else 2.dp))
                    Text(
                        text = "CH ${channelNumber.toString().padStart(2, '0')} · ${channel.group}",
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontSize = if (tiny) 7.5.sp else 8.5.sp,
                            letterSpacing = 1.5.sp,
                        ),
                        color = Color.White.copy(alpha = 0.62f),
                        maxLines = 1,
                    )
                }
                }
            }

            // 底部：正在播出 + 进度 + 接下来
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(start = 14.dp, end = 14.dp, bottom = 11.dp),
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    if (current != null) {
                        Box(
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(colors.brandSecondary.copy(alpha = 0.16f))
                                .border(1.dp, colors.brandSecondary.copy(alpha = 0.28f), RoundedCornerShape(5.dp))
                                .padding(horizontal = 6.dp, vertical = 2.dp),
                        ) {
                            Text(
                                text = "正在播出",
                                style = MaterialTheme.typography.labelSmall.copy(
                                    fontSize = 9.sp,
                                    fontWeight = FontWeight.Bold,
                                    letterSpacing = 0.4.sp,
                                ),
                                color = colors.brandSecondary,
                                maxLines = 1,
                            )
                        }
                        Spacer(Modifier.width(7.dp))
                    }
                    Text(
                        text = current?.title ?: when {
                            epgLoading -> "节目单加载中…"
                            epg.isEmpty() -> "暂无节目单"
                            else -> "暂无正在播出的节目"
                        },
                        style = MaterialTheme.typography.titleSmall.copy(
                            fontWeight = FontWeight.Bold,
                            fontSize = if (compact) 12.5.sp else 13.5.sp,
                            lineHeight = 18.sp,
                        ),
                        color = Color.White,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                }
                if (current != null) {
                    Spacer(Modifier.height(6.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        LiveProgressBar(
                            progress = current.progress(),
                            modifier = Modifier.weight(1f),
                        )
                        Spacer(Modifier.width(8.dp))
                        Text(
                            text = "${formatEpgTime(current.startMs)} – ${formatEpgTime(current.endMs)}",
                            style = MaterialTheme.typography.labelSmall.copy(
                                fontFamily = FontFamily.Monospace,
                                fontSize = 9.sp,
                                letterSpacing = 0.2.sp,
                            ),
                            color = Color.White.copy(alpha = 0.72f),
                            maxLines = 1,
                        )
                    }
                }
                if (next != null) {
                    Spacer(Modifier.height(5.dp))
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Text(
                            text = "接下来",
                            style = MaterialTheme.typography.labelSmall.copy(
                                fontFamily = FontFamily.Monospace,
                                fontSize = 8.sp,
                                letterSpacing = 0.9.sp,
                            ),
                            color = Color.White.copy(alpha = 0.42f),
                            maxLines = 1,
                        )
                        Text(
                            text = "${formatEpgTime(next.startMs)} ${next.title}",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                            color = Color.White.copy(alpha = 0.58f),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f),
                        )
                    }
                }
            }
        }
        }
    }
}

/* ---------------------------------------------------------------------------
 * 频道卡（竖屏 2/3 列）与频道行（横屏左栏）
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveChannelTile(
    channel: LiveChannel,
    favorite: Boolean,
    selected: Boolean,
    onClick: () -> Unit,
    onToggleFavorite: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val spec = remember(channel.name, channel.group) { liveEmblemSpec(channel.name, channel.group) }
    val shape = RoundedCornerShape(15.dp)
    val hasCatchup = !channel.catchupSource.isNullOrBlank()
    Box(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (selected) {
                    Brush.linearGradient(
                        listOf(colors.brand.copy(alpha = 0.17f), colors.brand.copy(alpha = 0.05f)),
                    )
                } else {
                    SolidColor(colors.surface)
                }
            )
            .border(
                1.dp,
                if (selected) colors.brand.copy(alpha = 0.55f) else colors.hairline,
                shape,
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(start = 10.dp, end = 6.dp, top = 10.dp, bottom = 10.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            ChannelEmblem(spec = spec, size = 38.dp)
            Spacer(Modifier.width(8.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = channel.name,
                    style = MaterialTheme.typography.labelLarge.copy(
                        fontWeight = FontWeight.Bold,
                        fontSize = 12.5.sp,
                        lineHeight = 17.sp,
                    ),
                    color = if (selected) colors.textPrimary else colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Spacer(Modifier.height(3.dp))
                Row(
                    modifier = Modifier.padding(end = 18.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    if (selected) {
                        Box(
                            modifier = Modifier
                                .size(4.dp)
                                .clip(CircleShape)
                                .background(colors.brandSecondary),
                        )
                    }
                    Text(
                        text = channel.group,
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp, lineHeight = 14.sp),
                        color = if (selected) colors.brandSecondary.copy(alpha = 0.92f) else colors.textTertiary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    if (hasCatchup) {
                        Text(
                            text = "· 回看",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp, lineHeight = 13.sp),
                            color = colors.textTertiary.copy(alpha = 0.85f),
                            maxLines = 1,
                        )
                    }
                }
            }
        }
        // 星标放右下角，避免和长频道名抢宽度
        Box(
            modifier = Modifier
                .align(Alignment.BottomEnd)
                .size(26.dp)
                .clip(CircleShape)
                .focusRing(CircleShape, scaleOnFocus = false)
                .clickableNoRipple(onToggleFavorite),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = if (favorite) Icons.Default.Star else Icons.Default.StarBorder,
                contentDescription = if (favorite) "取消收藏 ${channel.name}" else "收藏 ${channel.name}",
                tint = if (favorite) colors.brandSecondary else colors.textTertiary,
                modifier = Modifier.size(14.dp),
            )
        }
    }
}

@Composable
internal fun LiveChannelRow(
    channel: LiveChannel,
    number: Int,
    favorite: Boolean,
    selected: Boolean,
    onClick: () -> Unit,
    onToggleFavorite: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val spec = remember(channel.name, channel.group) { liveEmblemSpec(channel.name, channel.group) }
    val shape = RoundedCornerShape(11.dp)
    val hasCatchup = !channel.catchupSource.isNullOrBlank()
    Box(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (selected) {
                    Brush.horizontalGradient(
                        listOf(colors.brand.copy(alpha = 0.18f), colors.brand.copy(alpha = 0.04f)),
                    )
                } else {
                    SolidColor(Color.Transparent)
                }
            )
            .border(
                1.dp,
                if (selected) colors.brand.copy(alpha = 0.35f) else Color.Transparent,
                shape,
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick),
    ) {
        if (selected) {
            Box(
                modifier = Modifier
                    .align(Alignment.CenterStart)
                    .width(3.dp)
                    .height(26.dp)
                    .clip(RoundedCornerShape(3.dp))
                    .background(Brush.verticalGradient(listOf(colors.brandSecondary, colors.brand))),
            )
        }
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(start = 9.dp, end = 4.dp, top = 5.dp, bottom = 5.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = number.toString().padStart(2, '0'),
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 9.5.sp,
                ),
                color = if (selected) colors.brandSecondary else colors.textTertiary,
                textAlign = TextAlign.End,
                maxLines = 1,
                modifier = Modifier.width(20.dp),
            )
            Spacer(Modifier.width(6.dp))
            ChannelEmblem(spec = spec, size = 32.dp)
            Spacer(Modifier.width(8.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = channel.name,
                    style = MaterialTheme.typography.labelLarge.copy(
                        fontWeight = FontWeight.Bold,
                        fontSize = 12.5.sp,
                        lineHeight = 17.sp,
                    ),
                    color = if (selected) colors.textPrimary else colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Spacer(Modifier.height(2.dp))
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Text(
                        text = channel.group,
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.5.sp, lineHeight = 13.sp),
                        color = colors.textTertiary,
                        maxLines = 1,
                    )
                    if (hasCatchup) {
                        Text(
                            text = "· 回看",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp, lineHeight = 13.sp),
                            color = colors.textTertiary.copy(alpha = 0.8f),
                            maxLines = 1,
                        )
                    }
                }
            }
            Box(
                modifier = Modifier
                    .size(28.dp)
                    .clip(RoundedCornerShape(8.dp))
                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                    .clickableNoRipple(onToggleFavorite),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    imageVector = if (favorite) Icons.Default.Star else Icons.Default.StarBorder,
                    contentDescription = if (favorite) "取消收藏 ${channel.name}" else "收藏 ${channel.name}",
                    tint = if (favorite) colors.brandSecondary else colors.textTertiary,
                    modifier = Modifier.size(14.dp),
                )
            }
        }
    }
}

/* ---------------------------------------------------------------------------
 * 输入/筛选控件
 * ------------------------------------------------------------------------- */

/** 轻量搜索框（与原型一致：40dp 高、发丝边、聚焦时品牌描边、可一键清空）。 */
@Composable
internal fun LiveSearchField(
    value: String,
    onValueChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
    placeholder: String = "搜索频道 / 分组",
) {
    val colors = CatClaw.colors
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    var focused by remember { mutableStateOf(false) }
    val shape = RoundedCornerShape(if (compact) 11.dp else 13.dp)
    Row(
        modifier = modifier
            .height(if (compact) 34.dp else 42.dp)
            .clip(shape)
            .background(colors.surface)
            .border(
                1.dp,
                if (focused) colors.brand.copy(alpha = 0.55f) else colors.hairline,
                shape,
            )
            .padding(start = 10.dp, end = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(
            imageVector = Icons.Default.Search,
            contentDescription = null,
            tint = colors.textTertiary,
            modifier = Modifier.size(15.dp),
        )
        Spacer(Modifier.width(8.dp))
        BasicTextField(
            value = value,
            onValueChange = onValueChange,
            modifier = Modifier
                .weight(1f)
                .onFocusChanged { focused = it.isFocused },
            singleLine = true,
            textStyle = MaterialTheme.typography.bodySmall.copy(
                color = colors.textPrimary,
                fontSize = if (compact) 12.sp else 12.5.sp,
            ),
            cursorBrush = SolidColor(colors.brand),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = {
                keyboard?.hide()
                focusManager.clearFocus()
            }),
            decorationBox = { inner ->
                Box(contentAlignment = Alignment.CenterStart) {
                    if (value.isEmpty()) {
                        Text(
                            text = placeholder,
                            style = MaterialTheme.typography.bodySmall.copy(
                                fontSize = if (compact) 12.sp else 12.5.sp,
                            ),
                            color = colors.textTertiary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    inner()
                }
            },
        )
        if (value.isNotEmpty()) {
            Box(
                modifier = Modifier
                    .size(22.dp)
                    .clip(CircleShape)
                    .focusRing(CircleShape, scaleOnFocus = false)
                    .clickableNoRipple { onValueChange("") },
                contentAlignment = Alignment.Center,
            ) {
                Box(
                    modifier = Modifier
                        .size(18.dp)
                        .clip(CircleShape)
                        .background(Color.White.copy(alpha = 0.08f)),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = Icons.Default.Close,
                        contentDescription = "清空搜索",
                        tint = colors.textSecondary,
                        modifier = Modifier.size(11.dp),
                    )
                }
            }
        }
    }
}

/** 只看收藏（竖屏带“收藏”文字，横屏只留星标 + 数字）。 */
@Composable
internal fun LiveFavPill(
    selected: Boolean,
    count: Int,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(if (compact) 11.dp else 13.dp)
    Row(
        modifier = modifier
            .height(if (compact) 34.dp else 42.dp)
            .clip(shape)
            .background(if (selected) colors.brandSecondary.copy(alpha = 0.12f) else colors.surface)
            .border(
                1.dp,
                if (selected) colors.brandSecondary.copy(alpha = 0.45f) else colors.hairline,
                shape,
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(horizontal = if (compact) 9.dp else 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Icon(
            imageVector = if (selected) Icons.Default.Star else Icons.Default.StarBorder,
            contentDescription = if (selected) "取消只看收藏" else "只看收藏",
            tint = if (selected) colors.brandSecondary else colors.textSecondary,
            modifier = Modifier.size(14.dp),
        )
        if (!compact) {
            Text(
                text = "收藏",
                style = MaterialTheme.typography.labelMedium.copy(fontSize = 12.sp),
                color = if (selected) colors.brandSecondary else colors.textSecondary,
                maxLines = 1,
            )
        }
        Text(
            text = "$count",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontSize = 10.sp,
                fontWeight = FontWeight.Bold,
            ),
            color = if (selected) colors.brandSecondary else colors.textTertiary,
            maxLines = 1,
        )
    }
}

/** 分组小胶囊：选中是橙金渐变，未选中只有很淡的底色（不再每个都描边）。 */
@Composable
internal fun LiveGroupChip(
    text: String,
    count: Int,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(Radius.pill)
    val height = if (compact) 28.dp else 32.dp
    val textSize = if (compact) 11.sp else 12.sp
    Row(
        modifier = modifier
            .height(height)
            .clip(shape)
            .then(
                if (selected) {
                    Modifier.background(
                        Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)),
                        shape,
                    )
                } else {
                    Modifier.background(Color.White.copy(alpha = 0.04f))
                }
            )
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(horizontal = if (compact) 7.dp else 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelMedium.copy(
                fontSize = textSize,
                fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
            ),
            color = if (selected) colors.onBrand else colors.textSecondary,
            maxLines = 1,
        )
        Text(
            text = "$count",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontSize = if (compact) 9.sp else 10.sp,
                fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
            ),
            color = if (selected) colors.onBrand.copy(alpha = 0.66f) else colors.textTertiary,
            maxLines = 1,
        )
    }
}

/** 区块标题：LIVE CHANNELS / 全部频道 / 数量。 */
@Composable
internal fun LiveSectionHeader(
    eyebrow: String,
    title: String,
    count: Int,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column {
            Text(
                text = eyebrow,
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 9.5.sp,
                    letterSpacing = 1.8.sp,
                ),
                color = colors.brandSecondary,
                maxLines = 1,
            )
            Spacer(Modifier.height(4.dp))
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium.copy(
                    fontWeight = FontWeight.ExtraBold,
                    fontSize = 16.sp,
                    lineHeight = 21.sp,
                ),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Box(
            modifier = Modifier
                .clip(RoundedCornerShape(Radius.pill))
                .background(Color.White.copy(alpha = 0.05f))
                .border(1.dp, colors.hairline, RoundedCornerShape(Radius.pill))
                .padding(horizontal = 8.dp, vertical = 3.dp),
        ) {
            Text(
                text = "$count",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 11.sp,
                ),
                color = colors.textTertiary,
                maxLines = 1,
            )
        }
    }
}

/**
 * 竖屏顶部：LIVE CHANNELS 眉标 + 统计 + 「直播源」配置入口。
 *
 * <p>按真机反馈收掉大标题「直播」与右上角加号；多源也不再以胶囊平铺，统一收进右侧
 * 「直播源 · N」按钮（显示当前选中的源），点开弹窗选择 / 管理。</p>
 */
@Composable
internal fun LivePhoneHeader(
    meta: String,
    onOpenSources: () -> Unit,
    sourceSummary: String?,
    modifier: Modifier = Modifier,
    sourceCount: Int = 0,
) {
    val colors = CatClaw.colors
    Box(modifier = modifier.fillMaxWidth(), contentAlignment = Alignment.TopCenter) {
        Row(
            modifier = Modifier
                .widthIn(max = 720.dp)
                .fillMaxWidth()
                .padding(start = 22.dp, end = 16.dp, top = 9.dp, bottom = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    LivePulseDot()
                    Text(
                        text = "LIVE CHANNELS",
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontSize = 9.5.sp,
                            letterSpacing = 1.8.sp,
                        ),
                        color = colors.brandSecondary,
                        maxLines = 1,
                    )
                }
                Spacer(Modifier.height(4.dp))
                Text(
                    text = meta,
                    style = MaterialTheme.typography.labelMedium.copy(fontSize = 11.5.sp, lineHeight = 16.sp),
                    color = colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            if (sourceSummary != null) {
                Spacer(Modifier.width(10.dp))
                PhoneSourceConfigButton(summary = sourceSummary, count = sourceCount, onClick = onOpenSources)
            }
        }
    }
}

/** 单个「直播源」配置按钮：只显示当前源 + 源数量，点开配置弹窗再选。 */
@Composable
private fun PhoneSourceConfigButton(
    summary: String,
    count: Int,
    onClick: () -> Unit,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = Modifier
            .width(128.dp)
            .height(42.dp)
            .clip(shape)
            .background(colors.surface)
            .border(1.dp, colors.hairline, shape)
            .focusRing(shape, scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(start = 8.dp, end = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Box(
            modifier = Modifier.size(24.dp).clip(RoundedCornerShape(8.dp)).background(colors.brand.copy(alpha = 0.14f)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Default.Tune,
                contentDescription = null,
                tint = colors.brandSecondary,
                modifier = Modifier.size(13.dp),
            )
        }
        Column(modifier = Modifier.weight(1f)) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(3.dp),
            ) {
                Text(
                    text = "直播源",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontSize = 10.sp,
                        fontWeight = FontWeight.SemiBold,
                        letterSpacing = 0.2.sp,
                    ),
                    color = colors.textPrimary,
                    maxLines = 1,
                )
                if (count > 1) {
                    Text(
                        text = "$count",
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontSize = 8.sp,
                            fontWeight = FontWeight.Bold,
                        ),
                        color = colors.brandSecondary,
                        maxLines = 1,
                        modifier = Modifier
                            .clip(RoundedCornerShape(4.dp))
                            .background(colors.brand.copy(alpha = 0.12f))
                            .padding(horizontal = 3.dp, vertical = 1.dp),
                    )
                }
            }
            Spacer(Modifier.height(1.dp))
            Text(
                text = summary,
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 7.5.sp,
                ),
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Icon(
            imageVector = Icons.Default.ChevronRight,
            contentDescription = null,
            tint = colors.textTertiary,
            modifier = Modifier.size(11.dp),
        )
    }
}

/* ---------------------------------------------------------------------------
 * 空/加载/错误
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveFilteredEmpty(
    query: String,
    favoritesOnly: Boolean,
    onClear: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Column(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 12.dp, vertical = 28.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text = "没有匹配的频道",
            style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold, fontSize = 14.sp),
            color = colors.textPrimary,
        )
        Spacer(Modifier.height(5.dp))
        Text(
            text = when {
                favoritesOnly && query.isNotBlank() -> "收藏里没有包含「${query.trim()}」的频道"
                favoritesOnly -> "还没有收藏频道，点频道上的星标收藏"
                query.isNotBlank() -> "没有找到包含「${query.trim()}」的频道"
                else -> "当前筛选条件下没有频道"
            },
            style = MaterialTheme.typography.bodySmall.copy(fontSize = 12.sp, lineHeight = 18.sp),
            color = colors.textSecondary,
            textAlign = TextAlign.Center,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
        Spacer(Modifier.height(12.dp))
        SecondaryButton(text = "清除筛选", onClick = onClear, height = 36.dp)
    }
}

/** 竖屏加载骨架（舞台 + 列表），避免整页白屏跳动。 */
@Composable
internal fun LiveLoadingContent(tv: Boolean, modifier: Modifier = Modifier) {
    val colors = CatClaw.colors
    if (tv) {
        Box(modifier = modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                CircularProgressIndicator(
                    color = colors.brand,
                    strokeWidth = 2.5.dp,
                    modifier = Modifier.size(28.dp),
                )
                Spacer(Modifier.height(10.dp))
                Text(
                    text = "正在解析频道…",
                    style = MaterialTheme.typography.bodySmall.copy(fontSize = 12.sp),
                    color = colors.textSecondary,
                )
            }
        }
    } else {
        Column(
            modifier = modifier
                .fillMaxSize()
                .padding(horizontal = 16.dp, vertical = 6.dp),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(210.dp)
                    .skeleton(RoundedCornerShape(22.dp)),
            )
            Spacer(Modifier.height(14.dp))
            ListSkeleton(rows = 6, thumbWidth = 40.dp)
        }
    }
}

@Composable
internal fun LiveErrorContent(
    message: String,
    tv: Boolean,
    onRetry: () -> Unit,
    onOpenSources: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Box(
        modifier = modifier.fillMaxSize(),
        contentAlignment = if (tv) Alignment.Center else Alignment.TopCenter,
    ) {
        ErrorState(
            title = "直播源加载失败",
            message = message,
            onRetry = onRetry,
            modifier = Modifier
                .widthIn(max = 560.dp)
                .padding(horizontal = 16.dp, vertical = if (tv) 12.dp else 28.dp),
            secondaryText = "直播源管理",
            onSecondary = onOpenSources,
        )
    }
}

@Composable
internal fun LiveNoChannelsContent(
    tv: Boolean,
    onOpenSources: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Box(
        modifier = modifier.fillMaxSize(),
        contentAlignment = if (tv) Alignment.Center else Alignment.TopCenter,
    ) {
        EmptyState(
            icon = Icons.Default.LiveTv,
            title = "这个直播源没有频道",
            description = "换一个地址，或检查订阅里的直播源是否失效",
            actionText = "直播源管理",
            onAction = onOpenSources,
            modifier = Modifier
                .widthIn(max = 560.dp)
                .padding(vertical = if (tv) 12.dp else 28.dp),
        )
    }
}

/* ---------------------------------------------------------------------------
 * 日期/时间小工具（节目单窗口用）
 * ------------------------------------------------------------------------- */

internal fun formatLiveDateTitle(offset: Int, nowMs: Long = System.currentTimeMillis()): String {
    val cal = Calendar.getInstance()
    cal.timeInMillis = nowMs
    cal.add(Calendar.DAY_OF_YEAR, offset)
    return SimpleDateFormat("M月d日 · EEE", Locale.CHINA).format(cal.time)
}

internal fun formatLiveDayLabel(offset: Int, nowMs: Long = System.currentTimeMillis()): String =
    epgDayLabel(offset, nowMs)
