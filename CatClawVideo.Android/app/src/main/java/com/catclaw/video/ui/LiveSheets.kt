package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Pets
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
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
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import kotlinx.coroutines.delay

/**
 * 直播页改版 · 弹层与空态。
 *
 * <p>手机竖屏：底部抽屉；电视 / 横屏：居中卡片。两种形态共用同一套 Dialog 外壳，
 * 自己处理安全区与输入法，不依赖 Material 弹层的 TV 焦点行为。</p>
 */

/* ---------------------------------------------------------------------------
 * 弹层外壳
 * ------------------------------------------------------------------------- */

/** 吃掉落在弹层空白处的触摸，避免穿透到遮罩把弹层关掉。 */
private fun Modifier.blockTapsThrough(): Modifier = pointerInput(Unit) {
    awaitPointerEventScope {
        while (true) {
            // 只占住命中测试，避免点击穿透到遮罩；不消费事件，子级滚动/点击照常工作
            awaitPointerEvent()
        }
    }
}

@Composable
private fun LiveOverlay(
    onDismiss: () -> Unit,
    content: @Composable (portrait: Boolean, maxWidth: Dp, maxHeight: Dp) -> Unit,
) {
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(
            usePlatformDefaultWidth = false,
            decorFitsSystemWindows = false,
        ),
    ) {
        BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
            val portrait = maxWidth < maxHeight
            // 遮罩
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(CatClaw.colors.scrim.copy(alpha = 0.68f))
                    .clickableNoRipple(onDismiss),
            )
            // 安全区 + 输入法：手机竖屏的底部抽屉不会被导航栏/键盘压住
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(WindowInsets.safeDrawing)
                    .imePadding(),
            ) {
                BoxWithConstraints(
                    modifier = Modifier.fillMaxSize(),
                    contentAlignment = if (portrait) Alignment.BottomCenter else Alignment.Center,
                ) {
                    content(portrait, maxWidth, maxHeight)
                }
            }
        }
    }
}

@Composable
private fun LiveSheetSurface(
    modifier: Modifier,
    content: @Composable () -> Unit,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(24.dp)
    Column(
        modifier = modifier
            .shadow(26.dp, shape, clip = false)
            .clip(shape)
            .background(Brush.verticalGradient(listOf(colors.surfaceElevated, colors.surface)))
            .border(1.dp, colors.hairlineStrong, shape)
            .blockTapsThrough(),
    ) {
        content()
    }
}

/* ---------------------------------------------------------------------------
 * 空态（首次使用 / 没有直播源）与 URL 输入框
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveUrlInput(
    value: String,
    onValueChange: (String) -> Unit,
    onSubmit: () -> Unit,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
) {
    val colors = CatClaw.colors
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    var focused by remember { mutableStateOf(false) }
    val shape = RoundedCornerShape(if (compact) 11.dp else 13.dp)
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        modifier = modifier
            .height(if (compact) 40.dp else 44.dp)
            .clip(shape)
            .background(colors.surfaceSunken)
            .border(1.dp, if (focused) colors.brand.copy(alpha = 0.55f) else colors.hairlineStrong, shape)
            .onFocusChanged { focused = it.isFocused },
        singleLine = true,
        textStyle = MaterialTheme.typography.bodySmall.copy(
            color = colors.textPrimary,
            fontSize = if (compact) 12.sp else 12.5.sp,
        ),
        cursorBrush = SolidColor(colors.brand),
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
        keyboardActions = KeyboardActions(onDone = {
            keyboard?.hide()
            focusManager.clearFocus()
            onSubmit()
        }),
        decorationBox = { inner ->
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(horizontal = 11.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) {
                    Text(
                        text = "https://example.com/live.m3u",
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
}

@Composable
private fun EmptyOrbit(modifier: Modifier = Modifier, size: Dp = 92.dp) {
    val colors = CatClaw.colors
    Box(
        modifier = modifier
            .size(size)
            .drawBehind {
                val r = this.size.minDimension / 2f
                drawCircle(
                    brush = Brush.radialGradient(
                        colors = listOf(
                            colors.brandSecondary.copy(alpha = 0.26f),
                            colors.brand.copy(alpha = 0.08f),
                            Color.Transparent,
                        ),
                        center = Offset(this.size.width * 0.35f, this.size.height * 0.3f),
                        radius = r * 1.25f,
                    ),
                    radius = r,
                )
                drawCircle(
                    color = colors.brandSecondary.copy(alpha = 0.38f),
                    radius = r - 1.dp.toPx(),
                    style = Stroke(
                        width = 1.dp.toPx(),
                        pathEffect = PathEffect.dashPathEffect(floatArrayOf(6f, 6f), 0f),
                    ),
                )
                drawCircle(
                    color = colors.brand.copy(alpha = 0.12f),
                    radius = r + 10.dp.toPx(),
                    style = Stroke(width = 1.dp.toPx()),
                )
            },
        contentAlignment = Alignment.Center,
    ) {
        Box(
            modifier = Modifier
                .size(size * 0.48f)
                .clip(RoundedCornerShape(size * 0.16f))
                .background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand))),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                imageVector = Icons.Default.Pets,
                contentDescription = null,
                tint = colors.onBrand,
                modifier = Modifier.size(size * 0.27f),
            )
        }
    }
}

/**
 * 首次使用空态 / 没有任何直播源：说明 + 粘贴地址。
 *
 * <p>竖屏直接铺在页面上（不再套一层卡片）；电视端居中一张卡片，避免大片空黑。</p>
 */
@Composable
internal fun LiveEmptyHero(
    tv: Boolean,
    input: String,
    error: String?,
    onInputChange: (String) -> Unit,
    onSubmit: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val cardShape = RoundedCornerShape(24.dp)
    Column(
        modifier = modifier
            .then(
                if (tv) {
                    Modifier
                        .widthIn(max = 570.dp)
                        .fillMaxWidth()
                        .clip(cardShape)
                        .background(
                            Brush.verticalGradient(listOf(colors.surfaceElevated, colors.surface)),
                        )
                        .border(1.dp, colors.hairlineStrong, cardShape)
                        .padding(horizontal = 30.dp, vertical = 24.dp)
                } else {
                    Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 22.dp)
                }
            ),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        EmptyOrbit(size = if (tv) 80.dp else 92.dp)
        Spacer(Modifier.height(if (tv) 14.dp else 18.dp))
        Text(
            text = "NO SOURCE YET",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontSize = 9.5.sp,
                letterSpacing = 1.8.sp,
            ),
            color = colors.brandSecondary,
            maxLines = 1,
        )
        Spacer(Modifier.height(6.dp))
        Text(
            text = "还没有直播源",
            style = MaterialTheme.typography.headlineSmall.copy(
                fontWeight = FontWeight.ExtraBold,
                fontSize = if (tv) 21.sp else 22.sp,
            ),
            color = colors.textPrimary,
            maxLines = 1,
        )
        Spacer(Modifier.height(6.dp))
        Text(
            text = "粘贴一条 M3U / M3U8 / TVBox 直播源地址，频道会自动解析并保存在本机；订阅里自带的直播源也会自动同步到这里。",
            style = MaterialTheme.typography.bodySmall.copy(fontSize = 12.5.sp, lineHeight = 21.sp),
            color = colors.textSecondary,
            textAlign = TextAlign.Center,
            modifier = Modifier.widthIn(max = 380.dp),
        )
        Spacer(Modifier.height(if (tv) 16.dp else 18.dp))
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            LiveUrlInput(
                value = input,
                onValueChange = onInputChange,
                onSubmit = onSubmit,
                modifier = Modifier.weight(1f),
            )
            PrimaryButton(
                text = "解析并添加",
                onClick = onSubmit,
                height = 44.dp,
            )
        }
        if (!error.isNullOrBlank()) {
            Spacer(Modifier.height(8.dp))
            Text(
                text = error,
                style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.5.sp),
                color = colors.danger,
                modifier = Modifier.fillMaxWidth(),
            )
        }
        Spacer(Modifier.height(12.dp))
        Text(
            text = "频道只保存在本机 · 不内置任何直播源",
            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
            color = colors.textTertiary,
            textAlign = TextAlign.Center,
        )
    }
}

/* ---------------------------------------------------------------------------
 * 节目单弹层
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveEpgDialog(
    channel: LiveChannel?,
    channelNumber: Int,
    items: List<EpgItem>,
    loading: Boolean,
    dayOffset: Int,
    canReplay: Boolean,
    onDayChange: (Int) -> Unit,
    onReplay: (EpgItem) -> Unit,
    onPlayLive: () -> Unit,
    onReload: () -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = CatClaw.colors
    val dayFocus = remember { FocusRequester() }
    LaunchedEffect(dayOffset) {
        delay(80)
        runCatching { dayFocus.requestFocus() }
    }

    LiveOverlay(onDismiss = onDismiss) { portrait, maxWidth, maxHeight ->
        val sheetWidth = if (portrait) maxWidth.coerceAtMost(680.dp) else (maxWidth * 0.90f).coerceAtMost(590.dp)
        val sheetHeight = maxHeight * if (portrait) 0.88f else 0.90f
        val nowMs = remember(items, dayOffset) { System.currentTimeMillis() }
        val liveItem = if (dayOffset == 0) items.firstOrNull { it.isLive(nowMs) } else null
        val spec = channel?.let { remember(it.name, it.group) { liveEmblemSpec(it.name, it.group) } }

        LiveSheetSurface(modifier = Modifier.width(sheetWidth).height(sheetHeight)) {
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(start = 18.dp, end = 18.dp, top = 14.dp, bottom = 12.dp),
            ) {
                // 标题
                Row(verticalAlignment = Alignment.CenterVertically) {
                    if (channel != null && spec != null) {
                        ChannelEmblem(spec = spec, size = 44.dp, large = true)
                        Spacer(Modifier.width(11.dp))
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "PROGRAM GUIDE",
                            style = MaterialTheme.typography.labelSmall.copy(
                                fontFamily = FontFamily.Monospace,
                                fontSize = 9.sp,
                                letterSpacing = 1.6.sp,
                            ),
                            color = colors.brandSecondary,
                            maxLines = 1,
                        )
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = channel?.name ?: "节目单",
                            style = MaterialTheme.typography.titleLarge.copy(
                                fontWeight = FontWeight.ExtraBold,
                                fontSize = 18.sp,
                                lineHeight = 23.sp,
                            ),
                            color = colors.textPrimary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = buildString {
                                channel?.let {
                                    append(it.group)
                                    if (channelNumber > 0) {
                                        append(" · 频道 ")
                                        append(channelNumber.toString().padStart(2, '0'))
                                    }
                                }
                                if (canReplay) append(" · 支持回看")
                            },
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                            color = colors.textTertiary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    Spacer(Modifier.width(8.dp))
                    LiveIconButton(
                        icon = Icons.Default.Close,
                        contentDescription = "关闭节目单",
                        onClick = onDismiss,
                        size = 32.dp,
                        shape = RoundedCornerShape(11.dp),
                    )
                }

                Spacer(Modifier.height(10.dp))

                // 7 天日期条：手机窄屏可以横滑，电视 7 个刚好排开
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    EpgDayOffsets.forEach { offset ->
                        val selected = offset == dayOffset
                        val shape = RoundedCornerShape(9.dp)
                        Box(
                            modifier = Modifier
                                .height(30.dp)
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
                                .then(if (selected) Modifier.focusRequester(dayFocus) else Modifier)
                                .focusRing(shape, scaleOnFocus = false)
                                .clickable { if (!selected) onDayChange(offset) }
                                .padding(horizontal = 10.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = formatLiveDayLabel(offset),
                                style = MaterialTheme.typography.labelMedium.copy(
                                    fontSize = 10.5.sp,
                                    fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
                                ),
                                color = if (selected) colors.onBrand else colors.textSecondary,
                                maxLines = 1,
                            )
                        }
                    }
                }

                Spacer(Modifier.height(7.dp))

                // 日期 + 正在播出
                Row(
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text(
                        text = formatLiveDateTitle(dayOffset),
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            fontSize = 9.5.sp,
                        ),
                        color = colors.textTertiary,
                        maxLines = 1,
                    )
                    Spacer(Modifier.weight(1f))
                    Text(
                        text = when {
                            liveItem != null -> "正在播出：${liveItem.title}"
                            dayOffset == 0 -> "暂无正在播出"
                            dayOffset < 0 -> "历史节目"
                            else -> "节目预告"
                        },
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.5.sp),
                        color = if (liveItem != null) colors.brandSecondary else colors.textTertiary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                }

                Spacer(Modifier.height(5.dp))

                Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
                    when {
                        loading -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                CircularProgressIndicator(
                                    color = colors.brand,
                                    strokeWidth = 2.2.dp,
                                    modifier = Modifier.size(24.dp),
                                )
                                Spacer(Modifier.height(8.dp))
                                Text(
                                    text = "正在加载节目单…",
                                    style = MaterialTheme.typography.bodySmall.copy(fontSize = 12.sp),
                                    color = colors.textSecondary,
                                )
                            }
                        }
                        items.isEmpty() -> Column(
                            modifier = Modifier.fillMaxSize(),
                            verticalArrangement = Arrangement.Center,
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            Text(
                                text = if (dayOffset == 0) "暂无节目单" else "该日期暂无节目单",
                                style = MaterialTheme.typography.bodyMedium.copy(fontSize = 13.sp),
                                color = colors.textSecondary,
                            )
                            Spacer(Modifier.height(8.dp))
                            Box(
                                modifier = Modifier
                                    .clip(RoundedCornerShape(8.dp))
                                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                                    .clickableNoRipple(onReload)
                                    .padding(horizontal = 10.dp, vertical = 5.dp),
                            ) {
                                Text(
                                    text = "重新加载",
                                    style = MaterialTheme.typography.labelMedium.copy(fontSize = 11.5.sp),
                                    color = colors.brandSecondary,
                                )
                            }
                        }
                        else -> LazyColumn(
                            modifier = Modifier.fillMaxSize(),
                            verticalArrangement = Arrangement.spacedBy(2.dp),
                            contentPadding = PaddingValues(bottom = 4.dp),
                        ) {
                            itemsIndexed(
                                items,
                                key = { index, item -> "$index-${item.startMs}-${item.title}" },
                            ) { _, item ->
                                LiveEpgFullRow(
                                    item = item,
                                    dayOffset = dayOffset,
                                    nowMs = nowMs,
                                    canReplay = canReplay,
                                    onReplay = { onReplay(item) },
                                    onPlayLive = onPlayLive,
                                )
                            }
                        }
                    }
                }

                Spacer(Modifier.height(6.dp))
                Text(
                    text = when {
                        !canReplay -> "该频道暂不支持回看"
                        (channel?.catchupDays ?: 0) > 0 ->
                            "支持 ${channel?.catchupDays} 天回看 · 点击「回看」播放往期节目"
                        else -> "支持回看 · 点击「回看」播放往期节目"
                    },
                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                    color = colors.textTertiary,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        }
    }
}

/** 节目单里的一行：正在播出 → 点按看直播；往期 + 有 catchup → 回看；其余只作为焦点滚动项。 */
@Composable
private fun LiveEpgFullRow(
    item: EpgItem,
    dayOffset: Int,
    nowMs: Long,
    canReplay: Boolean,
    onReplay: () -> Unit,
    onPlayLive: () -> Unit,
) {
    val colors = CatClaw.colors
    val live = dayOffset == 0 && item.isLive(nowMs)
    val past = dayOffset < 0 || (dayOffset == 0 && item.endMs <= nowMs)
    val shape = RoundedCornerShape(11.dp)
    val clickableAction = when {
        live -> onPlayLive
        past && canReplay -> onReplay
        else -> null
    }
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
            .then(
                if (clickableAction != null) {
                    Modifier.clickable(onClick = clickableAction)
                } else {
                    Modifier.focusable()
                }
            )
            .padding(horizontal = 8.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (live) {
            Box(
                modifier = Modifier
                    .width(2.5.dp)
                    .height(28.dp)
                    .clip(RoundedCornerShape(3.dp))
                    .background(Brush.verticalGradient(listOf(colors.brandSecondary, colors.brand))),
            )
        }
        Text(
            text = "${formatEpgTime(item.startMs)} – ${formatEpgTime(item.endMs)}",
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                fontSize = 9.5.sp,
                letterSpacing = 0.1.sp,
            ),
            color = if (live) colors.brandSecondary else colors.textTertiary,
            maxLines = 1,
            modifier = Modifier.width(84.dp),
        )
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = item.title,
                style = MaterialTheme.typography.bodySmall.copy(
                    fontSize = 12.5.sp,
                    lineHeight = 18.sp,
                    fontWeight = if (live) FontWeight.Bold else FontWeight.Normal,
                ),
                color = when {
                    live -> colors.textPrimary
                    past -> colors.textTertiary
                    else -> colors.textSecondary
                },
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
            if (live) {
                Spacer(Modifier.height(5.dp))
                LiveProgressBar(progress = item.progress(nowMs))
            }
        }
        when {
            live -> Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(5.dp))
                    .background(colors.danger)
                    .padding(horizontal = 6.dp, vertical = 3.dp),
            ) {
                Text(
                    text = "LIVE",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.ExtraBold,
                        fontSize = 7.5.sp,
                        letterSpacing = 0.6.sp,
                    ),
                    color = Color.White,
                    maxLines = 1,
                )
            }
            past && canReplay -> Box(
                modifier = Modifier
                    .height(28.dp)
                    .clip(RoundedCornerShape(8.dp))
                    .background(colors.brandSecondary.copy(alpha = 0.08f))
                    .border(1.dp, colors.brandSecondary.copy(alpha = 0.32f), RoundedCornerShape(8.dp))
                    .focusRing(RoundedCornerShape(8.dp), scaleOnFocus = false)
                    .clickableNoRipple(onReplay)
                    .padding(horizontal = 9.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = "回看",
                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                    color = colors.brandSecondary,
                    maxLines = 1,
                )
            }
            past -> Text(
                text = "已播",
                style = MaterialTheme.typography.labelSmall.copy(
                    fontFamily = FontFamily.Monospace,
                    fontSize = 8.5.sp,
                ),
                color = colors.textTertiary,
                modifier = Modifier
                    .clip(RoundedCornerShape(5.dp))
                    .border(1.dp, colors.hairline, RoundedCornerShape(5.dp))
                    .padding(horizontal = 6.dp, vertical = 3.dp),
                maxLines = 1,
            )
        }
    }
}

/* ---------------------------------------------------------------------------
 * 直播源管理弹层
 * ------------------------------------------------------------------------- */

@Composable
internal fun LiveSourceDialog(
    urls: List<String>,
    currentUrl: String?,
    mergeAll: Boolean,
    input: String,
    error: String?,
    onInputChange: (String) -> Unit,
    onPickSource: (String) -> Unit,
    onPickMerge: () -> Unit,
    onRemoveSource: (String) -> Unit,
    onSubmit: () -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = CatClaw.colors
    val firstFocus = remember { FocusRequester() }
    LaunchedEffect(Unit) {
        delay(90)
        runCatching { firstFocus.requestFocus() }
    }
    LiveOverlay(onDismiss = onDismiss) { portrait, maxWidth, maxHeight ->
        val sheetWidth = if (portrait) maxWidth.coerceAtMost(680.dp) else (maxWidth * 0.90f).coerceAtMost(560.dp)
        val listMaxHeight = (maxHeight * 0.92f - 230.dp).coerceIn(110.dp, 300.dp)

        LiveSheetSurface(modifier = Modifier.width(sheetWidth).heightIn(max = maxHeight * 0.92f)) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(start = 18.dp, end = 18.dp, top = 14.dp, bottom = 14.dp),
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "LIVE SOURCES",
                            style = MaterialTheme.typography.labelSmall.copy(
                                fontFamily = FontFamily.Monospace,
                                fontSize = 9.sp,
                                letterSpacing = 1.6.sp,
                            ),
                            color = colors.brandSecondary,
                            maxLines = 1,
                        )
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = "直播源配置",
                            style = MaterialTheme.typography.titleLarge.copy(
                                fontWeight = FontWeight.ExtraBold,
                                fontSize = 19.sp,
                                lineHeight = 24.sp,
                            ),
                            color = colors.textPrimary,
                            maxLines = 1,
                        )
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = "${urls.size} 个源 · 点选即切换 · 只保存在本机",
                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                            color = colors.textTertiary,
                            maxLines = 1,
                        )
                    }
                    Spacer(Modifier.width(8.dp))
                    LiveIconButton(
                        icon = Icons.Default.Close,
                        contentDescription = "关闭直播源管理",
                        onClick = onDismiss,
                        size = 32.dp,
                        shape = RoundedCornerShape(11.dp),
                    )
                }

                Spacer(Modifier.height(10.dp))

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(max = listMaxHeight)
                        .verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    if (urls.size > 1) {
                        LiveSourceRow(
                            host = "全部源（合并）",
                            subtitle = "把 ${urls.size} 个源的频道合并成一个列表",
                            selected = mergeAll,
                            onClick = onPickMerge,
                            onDelete = null,
                            modifier = Modifier.focusRequester(firstFocus),
                        )
                    }
                    urls.forEachIndexed { index, url ->
                        LiveSourceRow(
                            host = hostOf(url),
                            subtitle = url,
                            selected = !mergeAll && currentUrl == url,
                            onClick = { onPickSource(url) },
                            onDelete = { onRemoveSource(url) },
                            modifier = if (urls.size <= 1 && index == 0) Modifier.focusRequester(firstFocus) else Modifier,
                        )
                    }
                    if (urls.isEmpty()) {
                        Text(
                            text = "还没有直播源，在下面粘贴一条地址即可。",
                            style = MaterialTheme.typography.bodySmall.copy(fontSize = 12.sp),
                            color = colors.textSecondary,
                            modifier = Modifier.padding(vertical = 10.dp),
                        )
                    }
                }

                Spacer(Modifier.height(10.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(1.dp)
                        .background(colors.hairline),
                )
                Spacer(Modifier.height(10.dp))

                Text(
                    text = "添加新源",
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontSize = 8.5.sp,
                        letterSpacing = 1.3.sp,
                    ),
                    color = colors.textTertiary,
                    maxLines = 1,
                )
                Spacer(Modifier.height(6.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    LiveUrlInput(
                        value = input,
                        onValueChange = onInputChange,
                        onSubmit = onSubmit,
                        modifier = Modifier.weight(1f),
                        compact = true,
                    )
                    PrimaryButton(
                        text = "解析并添加",
                        onClick = onSubmit,
                        height = 40.dp,
                    )
                }
                if (!error.isNullOrBlank()) {
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = error,
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp),
                        color = colors.danger,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                Spacer(Modifier.height(6.dp))
                Text(
                    text = "支持 M3U / M3U8 / TVBox 直播 txt；订阅里自带的直播源会自动同步到这里",
                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.5.sp),
                    color = colors.textTertiary,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

@Composable
private fun LiveSourceRow(
    host: String,
    subtitle: String,
    selected: Boolean,
    onClick: () -> Unit,
    onDelete: (() -> Unit)?,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(12.dp)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(
                if (selected) {
                    Brush.horizontalGradient(
                        listOf(colors.brand.copy(alpha = 0.14f), colors.brand.copy(alpha = 0.03f)),
                    )
                } else {
                    SolidColor(Color.White.copy(alpha = 0.025f))
                }
            )
            .border(
                1.dp,
                if (selected) colors.brand.copy(alpha = 0.42f) else colors.hairline,
                shape,
            )
            .padding(start = 4.dp, end = 4.dp, top = 3.dp, bottom = 3.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Row(
            modifier = Modifier
                .weight(1f)
                .clip(RoundedCornerShape(9.dp))
                .focusRing(RoundedCornerShape(9.dp), scaleOnFocus = false)
                .clickable(onClick = onClick)
                .padding(start = 8.dp, end = 6.dp, top = 6.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            // 单选圆点
            Box(
                modifier = Modifier
                    .size(16.dp)
                    .clip(CircleShape)
                    .border(
                        1.5.dp,
                        if (selected) colors.brand else Color.White.copy(alpha = 0.28f),
                        CircleShape,
                    ),
                contentAlignment = Alignment.Center,
            ) {
                if (selected) {
                    Box(
                        modifier = Modifier
                            .size(8.dp)
                            .clip(CircleShape)
                            .background(colors.brandSecondary),
                    )
                }
            }
            Spacer(Modifier.width(9.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = host,
                    style = MaterialTheme.typography.labelLarge.copy(
                        fontWeight = FontWeight.Bold,
                        fontSize = 12.5.sp,
                        lineHeight = 17.sp,
                    ),
                    color = colors.textPrimary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Spacer(Modifier.height(2.dp))
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontSize = 9.5.sp,
                        lineHeight = 13.sp,
                    ),
                    color = colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        if (onDelete != null) {
            Box(
                modifier = Modifier
                    .size(34.dp)
                    .clip(RoundedCornerShape(9.dp))
                    .focusRing(RoundedCornerShape(9.dp), scaleOnFocus = false)
                    .clickableNoRipple(onDelete),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    imageVector = Icons.Default.DeleteOutline,
                    contentDescription = "移除直播源",
                    tint = colors.textTertiary,
                    modifier = Modifier.size(16.dp),
                )
            }
        }
    }
}
