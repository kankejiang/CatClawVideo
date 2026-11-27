package com.catclaw.video.ui.components

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Motion
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.delay

/**
 * 轻量反馈（Snackbar）。
 *
 * <p>为什么不用 Material 的 SnackbarHost：它的默认样式（深底全宽 + 底部贴边）
 * 在影院暗色里像一条「系统提示」，与画面语言冲突。这里做成浮动胶囊，
 * 从底部滑入、2.4s 自动消失，只承载「已切换站点 / 已收藏 / 已删除」这类短反馈。</p>
 */
class CatClawSnackbarState {

    data class Message(val id: Int, val text: String)

    var current: Message? by mutableStateOf(null)
        private set

    private var nextId = 0

    fun show(text: String) {
        current = Message(++nextId, text)
    }

    fun dismiss() {
        current = null
    }
}

val LocalSnackbar = staticCompositionLocalOf<CatClawSnackbarState> {
    error("CatClawSnackbarState 未提供：请在根 NavHost 外层包 CompositionLocalProvider(LocalSnackbar provides ...)")
}

@Composable
fun CatClawSnackbarHost(
    state: CatClawSnackbarState,
    modifier: Modifier = Modifier,
) {
    val message = state.current
    var lastText by remember { mutableStateOf("") }

    LaunchedEffect(message?.id) {
        val m = message ?: return@LaunchedEffect
        lastText = m.text
        delay(2_400)
        if (state.current?.id == m.id) state.dismiss()
    }

    AnimatedVisibility(
        visible = message != null,
        modifier = modifier,
        enter = fadeIn(tweenIn()) + slideInVertically(initialOffsetY = { it / 2 }, animationSpec = tweenIn()),
        exit = fadeOut(tweenOut()) + slideOutVertically(targetOffsetY = { it / 2 }, animationSpec = tweenOut()),
    ) {
        Row(
            modifier = Modifier
                .clip(RoundedCornerShape(Radius.pill))
                .background(CatClaw.colors.surfaceElevated.copy(alpha = 0.96f))
                .border(1.dp, CatClaw.colors.hairline, RoundedCornerShape(Radius.pill))
                .padding(horizontal = Space.lg, vertical = Space.md),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Space.sm),
        ) {
            Box(
                modifier = Modifier
                    .size(6.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(CatClaw.colors.brand),
            )
            Text(
                text = lastText,
                style = MaterialTheme.typography.bodySmall,
                color = CatClaw.colors.textPrimary,
            )
        }
    }
}

private fun <T> tweenIn(): androidx.compose.animation.core.FiniteAnimationSpec<T> =
    androidx.compose.animation.core.tween(Motion.base)

private fun <T> tweenOut(): androidx.compose.animation.core.FiniteAnimationSpec<T> =
    androidx.compose.animation.core.tween(Motion.fast)
