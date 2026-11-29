package com.catclaw.video.ui.components

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 按钮体系（与原型一致：主按钮是橙金渐变，其余都是暗面板）。
 *
 * <ul>
 *   <li>[PrimaryButton] — 页面唯一主动作（立即播放 / 加载订阅 / 重试）</li>
 *   <li>[SecondaryButton] — 次要动作（换源、取消）</li>
 *   <li>[GhostButton] — 低权重文字动作（清除、跳过）</li>
 *   <li>[DangerButton] — 不可逆动作，仅在确认弹窗里出现</li>
 * </ul>
 */
@Composable
fun PrimaryButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    loading: Boolean = false,
    icon: ImageVector? = null,
    height: Dp = Sizes.button,
) {
    val colors = CatClaw.colors
    val active = enabled && !loading
    val shape = CatClawShape.button
    Row(
        modifier = modifier
            .height(height)
            .clip(shape)
            .then(
                if (enabled) {
                    Modifier.background(
                        Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)),
                        shape,
                    )
                } else {
                    Modifier.background(colors.brand.copy(alpha = 0.35f), shape)
                }
            )
            .focusRing(shape)
            .clickable(enabled = active) { onClick() }
            .padding(horizontal = Space.xl),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        if (loading) {
            CircularProgressIndicator(
                modifier = Modifier.size(16.dp),
                strokeWidth = 2.dp,
                color = colors.onBrand,
            )
            Spacer(Modifier.width(Space.sm))
        } else if (icon != null) {
            Icon(icon, contentDescription = null, tint = colors.onBrand, modifier = Modifier.size(17.dp))
            Spacer(Modifier.width(Space.sm))
        }
        Text(
            text = text,
            style = MaterialTheme.typography.labelLarge,
            color = colors.onBrand,
            maxLines = 1,
        )
    }
}

@Composable
fun SecondaryButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    icon: ImageVector? = null,
    height: Dp = Sizes.button,
) {
    val colors = CatClaw.colors
    OutlinedButton(
        onClick = onClick,
        modifier = modifier
            .height(height)
            .focusRing(CatClawShape.button),
        enabled = enabled,
        shape = CatClawShape.button,
        border = BorderStroke(1.dp, if (enabled) colors.hairlineStrong else colors.hairline),
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = colors.surface,
            contentColor = colors.textPrimary,
            disabledContentColor = colors.textTertiary,
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.lg),
    ) {
        if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(17.dp))
            Spacer(Modifier.width(Space.sm))
        }
        Text(text = text, style = MaterialTheme.typography.labelLarge, maxLines = 1)
    }
}

@Composable
fun GhostButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val colors = CatClaw.colors
    TextButton(
        onClick = onClick,
        modifier = modifier
            .height(Sizes.buttonSmall)
            .focusRing(CatClawShape.button),
        enabled = enabled,
        colors = ButtonDefaults.textButtonColors(
            contentColor = colors.textSecondary,
            disabledContentColor = colors.textTertiary.copy(alpha = 0.6f),
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.md),
    ) {
        Text(text = text, style = MaterialTheme.typography.labelLarge)
    }
}

@Composable
fun DangerButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val colors = CatClaw.colors
    Button(
        onClick = onClick,
        modifier = modifier
            .height(Sizes.button)
            .focusRing(CatClawShape.button),
        enabled = enabled,
        shape = CatClawShape.button,
        colors = ButtonDefaults.buttonColors(
            containerColor = colors.danger.copy(alpha = 0.16f),
            contentColor = colors.danger,
            disabledContainerColor = colors.danger.copy(alpha = 0.08f),
            disabledContentColor = colors.danger.copy(alpha = 0.5f),
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.xl),
        elevation = ButtonDefaults.buttonElevation(defaultElevation = 0.dp),
    ) {
        Text(text = text, style = MaterialTheme.typography.labelLarge)
    }
}

/** 圆形图标按钮。顶栏 / 播放器叠层用。 */
@Composable
fun RoundIconButton(
    icon: ImageVector,
    contentDescription: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    tint: Color = CatClaw.colors.textPrimary,
    containerColor: Color = CatClaw.colors.surfaceElevated,
    size: Dp = 38.dp,
    bordered: Boolean = true,
) {
    Box(
        modifier = modifier
            .size(size)
            .clip(CircleShape)
            .background(containerColor)
            .then(if (bordered) Modifier.border(1.dp, CatClaw.colors.hairline, CircleShape) else Modifier)
            .focusRing(CircleShape)
            .clickableNoRipple(onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(icon, contentDescription = contentDescription, tint = tint, modifier = Modifier.size(size * 0.47f))
    }
}

/** 一行里并排两个按钮时的等宽容器（确认弹窗底部用）。 */
@Composable
fun DialogActions(
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    Row(
        modifier = modifier,
        horizontalArrangement = Arrangement.spacedBy(Space.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) { content() }
}
