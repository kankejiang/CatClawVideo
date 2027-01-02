package com.catclaw.video.ui.components

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Motion

/**
 * 组件库基础修饰符。
 *
 * <p>全站交互反馈只有三种，统一在这里实现，避免每个页面各写一套：</p>
 * <ol>
 *   <li>按压：卡片/海报缩到 0.97，120ms —— 触屏上「有回应」的最低成本。</li>
 *   <li>聚焦：1.5dp 品牌色描边 —— 给遥控器/键盘用户（本项目脱胎于 TVBox 生态）。</li>
 *   <li>骨架：底色透明度呼吸 —— 加载态不用转圈铺满整页。</li>
 * </ol>
 */

/** 无水波纹点击（大图/海报列表用，避免一层灰色涟漪破坏画面）。 */
fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier =
    clickableNoRipple(enabled = true, onClick = onClick)

fun Modifier.clickableNoRipple(enabled: Boolean, onClick: () -> Unit): Modifier = this.clickable(
    enabled = enabled,
    interactionSource = null,
    indication = null,
    onClick = onClick,
)

/**
 * 按压缩放。需要外部提供 [interactionSource] 以便同时用于 clickable。
 */
fun Modifier.pressScale(
    interactionSource: MutableInteractionSource,
    pressedScale: Float = 0.97f,
): Modifier = composed {
    val pressed by interactionSource.collectIsPressedAsState()
    val scale by animateFloatAsState(
        targetValue = if (pressed) pressedScale else 1f,
        animationSpec = tween(Motion.fast),
        label = "press-scale",
    )
    graphicsLayer {
        scaleX = scale
        scaleY = scale
    }
}

/**
 * 焦点描边（遥控器/键盘导航时可见）。只在获得焦点时绘制并轻微放大，不影响触屏。
 *
 * <p>[scaleOnFocus] 对整行宽度的条目要关掉，否则放大后会越出屏幕边缘。</p>
 */
fun Modifier.focusRing(
    shape: Shape = CatClawShape.card,
    width: Dp = 2.dp,
    scaleOnFocus: Boolean = true,
): Modifier = composed {
    val color = CatClaw.colors.brand
    var focused by remember { mutableStateOf(false) }
    val scale by animateFloatAsState(
        targetValue = if (focused && scaleOnFocus) 1.04f else 1f,
        animationSpec = tween(Motion.fast),
        label = "focus-scale",
    )
    this
        .onFocusChanged { focused = it.isFocused }
        .graphicsLayer {
            scaleX = scale
            scaleY = scale
        }
        .then(
            if (focused) Modifier.border(width, color, shape) else Modifier
        )
}

/** 1dp 发丝描边（暗色下代替阴影，勾勒卡片边界）。 */
fun Modifier.hairline(shape: Shape = CatClawShape.card): Modifier = composed {
    border(1.dp, CatClaw.colors.hairline, shape)
}

/** 骨架屏底色（呼吸动画）。 */
fun Modifier.skeleton(shape: Shape = CatClawShape.poster): Modifier = composed {
    val base = CatClaw.colors.skeleton
    val transition = rememberInfiniteTransition(label = "skeleton")
    val alpha by transition.animateFloat(
        initialValue = 0.55f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(900, easing = LinearEasing),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "skeleton-alpha",
    )
    clip(shape).background(base.copy(alpha = alpha))
}
