package com.catclaw.video.ui.components

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Motion
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 选择芯片（分类、线路、站点筛选）。
 *
 * <p>选中态是橙金渐变 + 深色字，未选中是暗面板 + 发丝边 —— 与原型一致，
 * 一眼能看出「当前选的是哪一个」。</p>
 */
@Composable
fun CatClawChip(
    text: String,
    selected: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    leadingIcon: ImageVector? = null,
    trailingText: String? = null,
    loading: Boolean = false,
    enabled: Boolean = true,
) {
    val colors = CatClaw.colors
    val shape = RoundedCornerShape(Radius.pill)
    val active = enabled && !loading
    val container by animateColorAsState(
        targetValue = if (selected) Color.Transparent else colors.surface,
        animationSpec = tween(Motion.fast),
        label = "chip-bg",
    )
    val content = if (selected) colors.onBrand else colors.textSecondary
    Row(
        modifier = modifier
            .height(Sizes.chip)
            .clip(shape)
            .then(
                if (selected) {
                    Modifier.background(
                        Brush.linearGradient(listOf(colors.brandSecondary, colors.brand)),
                        shape,
                    )
                } else {
                    Modifier.background(container, shape)
                        .border(1.dp, colors.hairline, shape)
                }
            )
            .focusRing(shape)
            .clickable(enabled = active, onClick = onClick)
            .padding(horizontal = Space.md),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Space.xs),
    ) {
        if (loading) {
            CircularProgressIndicator(
                modifier = Modifier.size(13.dp),
                strokeWidth = 1.6.dp,
                color = content,
            )
        } else if (leadingIcon != null) {
            Icon(leadingIcon, contentDescription = null, tint = content, modifier = Modifier.size(14.dp))
        }
        Text(
            text = text,
            style = MaterialTheme.typography.labelMedium,
            color = content,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
        if (!trailingText.isNullOrBlank()) {
            Text(
                text = trailingText,
                style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                color = content.copy(alpha = 0.72f),
            )
        }
    }
}

/**
 * 分段标签（「继续观看 / 收藏」这类视图切换）。
 * 容器下沉、选中项浮起，整行等分且选中唯一。
 */
@Composable
fun CatClawSegmentedTabs(
    tabs: List<String>,
    selectedIndex: Int,
    onSelect: (Int) -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    Row(
        modifier = modifier
            .fillMaxWidth()
            .height(40.dp)
            .clip(RoundedCornerShape(Radius.sm))
            .background(colors.surface)
            .border(1.dp, colors.hairline, RoundedCornerShape(Radius.sm))
            .padding(3.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        tabs.forEachIndexed { index, label ->
            val selected = index == selectedIndex
            val bg by animateColorAsState(
                targetValue = if (selected) colors.surfaceElevated else Color.Transparent,
                animationSpec = tween(Motion.fast),
                label = "tab-bg",
            )
            val fg by animateColorAsState(
                targetValue = if (selected) colors.textPrimary else colors.textTertiary,
                animationSpec = tween(Motion.fast),
                label = "tab-fg",
            )
            Box(
                modifier = Modifier
                    .weight(1f)
                    .height(34.dp)
                    .clip(RoundedCornerShape(7.dp))
                    .background(bg)
                    .focusRing(RoundedCornerShape(7.dp), scaleOnFocus = false)
                    .clickable { onSelect(index) },
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = label,
                    style = MaterialTheme.typography.labelMedium,
                    color = fg,
                    maxLines = 1,
                )
            }
        }
    }
}

/** 带数量的小标签（「共 24 集」「12」），跟在标题后面。 */
@Composable
fun CountTag(text: String, modifier: Modifier = Modifier) {
    Box(
        modifier = modifier
            .clip(RoundedCornerShape(5.dp))
            .background(CatClaw.colors.surfaceElevated)
            .padding(horizontal = 6.dp, vertical = 2.dp),
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = CatClaw.colors.textSecondary,
        )
    }
}

/** 状态点 + 文案（站点可用性、线路状态）。 */
@Composable
fun StatusDot(
    text: String,
    color: Color,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier = modifier,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(5.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(color),
        )
        Spacer(Modifier.width(5.dp))
        Text(text = text, style = MaterialTheme.typography.labelSmall, color = color)
    }
}
