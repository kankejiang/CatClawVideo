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
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 按钮体系。
 *
 * <p>只有四级，够用且不会出现「这个页面主按钮是蓝的、那个页面是灰的」：</p>
 * <ul>
 *   <li>[PrimaryButton] — 页面唯一主动作（开始播放 / 加载订阅 / 重试）</li>
 *   <li>[SecondaryButton] — 次要动作（换源、取消）</li>
 *   <li>[GhostButton] — 低权重文字动作（清除、跳过）</li>
 *   <li>[DangerButton] — 不可逆动作（清空历史），仅在确认弹窗里出现</li>
 * </ul>
 *
 * <p>状态覆盖：默认 / 按压（亮度变化 + 由父级控制缩放）/ 禁用（40% 内容色）/
 * 加载（替换左侧图标为 16dp 转圈，点击被吞掉）。</p>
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
    Button(
        onClick = { if (!loading) onClick() },
        modifier = modifier.height(height),
        enabled = enabled && !loading,
        shape = CatClawShape.button,
        colors = ButtonDefaults.buttonColors(
            containerColor = colors.brand,
            contentColor = colors.onBrand,
            disabledContainerColor = colors.brand.copy(alpha = 0.35f),
            disabledContentColor = colors.onBrand.copy(alpha = 0.6f),
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.xl),
        elevation = ButtonDefaults.buttonElevation(defaultElevation = 0.dp),
    ) {
        if (loading) {
            CircularProgressIndicator(
                modifier = Modifier.size(16.dp),
                strokeWidth = 2.dp,
                color = colors.onBrand,
            )
            Spacer(Modifier.width(Space.sm))
        } else if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(Space.sm))
        }
        Text(text = text, style = MaterialTheme.typography.labelLarge, maxLines = 1)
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
        modifier = modifier.height(height),
        enabled = enabled,
        shape = CatClawShape.button,
        border = BorderStroke(1.dp, if (enabled) colors.hairline else colors.hairline.copy(alpha = 0.5f)),
        colors = ButtonDefaults.outlinedButtonColors(
            containerColor = Color.Transparent,
            contentColor = colors.textPrimary,
            disabledContentColor = colors.textTertiary,
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.lg),
    ) {
        if (icon != null) {
            Icon(icon, contentDescription = null, modifier = Modifier.size(18.dp))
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
        modifier = modifier.height(Sizes.buttonSmall),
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
        modifier = modifier.height(Sizes.button),
        enabled = enabled,
        shape = CatClawShape.button,
        colors = ButtonDefaults.buttonColors(
            containerColor = colors.danger,
            contentColor = Color.White,
            disabledContainerColor = colors.danger.copy(alpha = 0.35f),
            disabledContentColor = Color.White.copy(alpha = 0.6f),
        ),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = Space.xl),
        elevation = ButtonDefaults.buttonElevation(defaultElevation = 0.dp),
    ) {
        Text(text = text, style = MaterialTheme.typography.labelLarge)
    }
}

/**
 * 圆形图标按钮。顶栏/播放器叠层用。
 *
 * @param containerColor 传 [Color.Transparent] 时不出底，只留图标
 */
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
