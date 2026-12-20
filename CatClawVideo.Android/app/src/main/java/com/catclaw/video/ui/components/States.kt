package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 三类「非内容」状态统一收在这里。
 *
 * <p>约定：</p>
 * <ul>
 *   <li><b>空态</b>——告诉用户「这里本该有什么」+ 给一个能立刻做的动作；</li>
 *   <li><b>错误态</b>——一句话说清原因（可展开看细节），主按钮永远是「重试」；</li>
 *   <li><b>加载态</b>——用骨架占位而不是居中转圈，避免整页白屏跳动。</li>
 * </ul>
 */

@Composable
fun EmptyState(
    icon: ImageVector,
    title: String,
    modifier: Modifier = Modifier,
    description: String? = null,
    actionText: String? = null,
    onAction: (() -> Unit)? = null,
    compact: Boolean = false,
) {
    val colors = CatClaw.colors
    Column(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = Space.xl, vertical = if (compact) Space.xl else Space.huge),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier
                .size(if (compact) 48.dp else 64.dp)
                .clip(CircleShape)
                .background(colors.surface)
                .border(1.dp, colors.hairline, CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                icon,
                contentDescription = null,
                tint = colors.textTertiary,
                modifier = Modifier.size(if (compact) 20.dp else 26.dp),
            )
        }
        Spacer(Modifier.height(Space.md))
        Text(
            text = title,
            style = if (compact) MaterialTheme.typography.titleMedium else MaterialTheme.typography.headlineSmall,
            color = colors.textPrimary,
            textAlign = TextAlign.Center,
        )
        if (!description.isNullOrBlank()) {
            Spacer(Modifier.height(Space.sm))
            Text(
                text = description,
                style = MaterialTheme.typography.bodySmall,
                color = colors.textTertiary,
                textAlign = TextAlign.Center,
            )
        }
        if (actionText != null && onAction != null) {
            Spacer(Modifier.height(Space.lg))
            PrimaryButton(text = actionText, onClick = onAction)
        }
    }
}

@Composable
fun ErrorState(
    title: String,
    message: String,
    onRetry: () -> Unit,
    modifier: Modifier = Modifier,
    secondaryText: String? = null,
    onSecondary: (() -> Unit)? = null,
    primaryText: String = "重试",
    tertiaryText: String? = null,
    onTertiary: (() -> Unit)? = null,
) {
    val colors = CatClaw.colors
    Column(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = Space.xl, vertical = Space.huge),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier
                .size(56.dp)
                .clip(CircleShape)
                .background(colors.danger.copy(alpha = 0.12f))
                .border(1.dp, colors.danger.copy(alpha = 0.28f), CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                Icons.Outlined.Info,
                contentDescription = null,
                tint = colors.danger,
                modifier = Modifier.size(24.dp),
            )
        }
        Spacer(Modifier.height(Space.md))
        Text(
            text = title,
            style = MaterialTheme.typography.titleMedium,
            color = colors.textPrimary,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(Space.xs))
        Text(
            text = message,
            style = MaterialTheme.typography.bodySmall,
            color = colors.textSecondary,
            textAlign = TextAlign.Center,
            maxLines = 6,
            overflow = TextOverflow.Ellipsis,
        )
        Spacer(Modifier.height(Space.lg))
        Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
            PrimaryButton(text = primaryText, onClick = onRetry)
            if (secondaryText != null && onSecondary != null) {
                SecondaryButton(text = secondaryText, onClick = onSecondary)
            }
            if (tertiaryText != null && onTertiary != null) {
                SecondaryButton(text = tertiaryText, onClick = onTertiary)
            }
        }
    }
}

/** 海报墙骨架：保持与真实网格一致的列宽与间距，加载完成不跳动。 */
@Composable
fun PosterGridSkeleton(
    columns: Int,
    modifier: Modifier = Modifier,
    rows: Int = 3,
    gap: androidx.compose.ui.unit.Dp = 10.dp,
) {
    Column(modifier = modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(14.dp)) {
        repeat(rows) {
            Row(horizontalArrangement = Arrangement.spacedBy(gap)) {
                repeat(columns) {
                    Column(modifier = Modifier.weight(1f)) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .aspectRatio(Sizes.posterAspect)
                                .skeleton(CatClawShape.poster),
                        )
                        Spacer(Modifier.height(6.dp))
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(0.78f)
                                .height(11.dp)
                                .skeleton(RoundedCornerShape(Radius.xs)),
                        )
                    }
                }
            }
        }
    }
}

/** 列表骨架（我的 / 站点列表）。 */
@Composable
fun ListSkeleton(
    rows: Int = 5,
    modifier: Modifier = Modifier,
    thumbWidth: androidx.compose.ui.unit.Dp = 52.dp,
) {
    Column(modifier = modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Space.md)) {
        repeat(rows) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .width(thumbWidth)
                        .aspectRatio(Sizes.posterAspect)
                        .skeleton(CatClawShape.poster),
                )
                Spacer(Modifier.width(Space.md))
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(7.dp)) {
                    Box(Modifier.fillMaxWidth(0.55f).height(12.dp).skeleton(RoundedCornerShape(Radius.xs)))
                    Box(Modifier.fillMaxWidth(0.32f).height(10.dp).skeleton(RoundedCornerShape(Radius.xs)))
                }
            }
        }
    }
}

/** 行内提示条（不阻断操作，例如「该分类为空，已显示首页推荐」）。 */
@Composable
fun InlineNote(
    text: String,
    modifier: Modifier = Modifier,
    tone: Color = CatClaw.colors.textSecondary,
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(Radius.sm))
            .background(CatClaw.colors.surface)
            .border(1.dp, CatClaw.colors.hairline, RoundedCornerShape(Radius.sm))
            .padding(horizontal = Space.md, vertical = Space.sm),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(4.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(tone),
        )
        Spacer(Modifier.width(Space.sm))
        Text(
            text = text,
            style = MaterialTheme.typography.labelMedium,
            color = CatClaw.colors.textSecondary,
        )
    }
}

/** 底部分页状态：加载中 / 没有更多。 */
@Composable
fun FooterStatus(
    loading: Boolean,
    hasMore: Boolean,
    modifier: Modifier = Modifier,
    endText: String = "没有更多了",
) {
    Box(
        modifier = modifier
            .fillMaxWidth()
            .padding(vertical = Space.lg),
        contentAlignment = Alignment.Center,
    ) {
        if (loading) {
            CircularProgressIndicator(
                modifier = Modifier.size(20.dp),
                strokeWidth = 2.dp,
                color = CatClaw.colors.textTertiary,
            )
        } else if (!hasMore) {
            Text(
                text = endText,
                style = MaterialTheme.typography.labelSmall,
                color = CatClaw.colors.textTertiary,
            )
        }
    }
}
