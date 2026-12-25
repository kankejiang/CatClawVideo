package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.provider.CrossSourceCandidate
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space

/**
 * 跨源找回候选弹层：搜索进度边到边显示，同名结果排前面；
 * 点击后由上层先验证详情，再把收藏别名/进度迁移过去。
 */
@Composable
fun CrossSourceSearchSheet(
    title: String,
    sitesTotal: Int,
    sitesDone: Int,
    searching: Boolean,
    candidates: List<CrossSourceCandidate>,
    validatingKey: String?,
    failedKeys: Set<String>,
    message: String?,
    onPick: (VodItem) -> Unit,
    onRetry: () -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = CatClaw.colors
    val firstFocus = remember { FocusRequester() }
    val firstCandidate = candidates.firstOrNull()
    CatClawSheet(onDismiss = onDismiss, contentFocus = firstFocus) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = Space.screenH)
                .padding(bottom = Space.lg),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "跨源找回",
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.textPrimary,
                    )
                    Spacer(Modifier.width(Space.xs))
                    Text(
                        text = "《$title》",
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.textSecondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.height(Space.sm))
            Text(
                text = when {
                    searching && sitesTotal > 0 -> "正在当前订阅的 $sitesTotal 个可搜站点里查找 · 已完成 $sitesDone"
                    searching -> "正在搜索当前订阅的可搜站点…"
                    sitesTotal > 0 -> "已搜索 $sitesTotal 个站点 · 找到 ${candidates.size} 个候选"
                    else -> "当前订阅没有其他可搜站点"
                },
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
            )
            if (searching) {
                Spacer(Modifier.height(Space.xs))
                LinearProgressIndicator(
                    modifier = Modifier.fillMaxWidth(),
                    color = colors.brand,
                    trackColor = colors.surfaceElevated,
                )
            }
            message?.let {
                Spacer(Modifier.height(Space.sm))
                Text(
                    text = it,
                    style = MaterialTheme.typography.bodySmall,
                    color = colors.textSecondary,
                )
            }
            Spacer(Modifier.height(Space.sm))
            if (candidates.isEmpty() && !searching) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(vertical = Space.lg),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(
                        text = "没有找到候选",
                        style = MaterialTheme.typography.bodyMedium,
                        color = colors.textSecondary,
                    )
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "可以重试，或确认片名年份后手动在搜索页查找。",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textTertiary,
                    )
                    Spacer(Modifier.height(Space.sm))
                    if (sitesTotal > 0) {
                        GhostButton(
                            text = "重新搜索",
                            onClick = onRetry,
                            modifier = Modifier.focusRequester(firstFocus),
                        )
                    }
                }
            } else {
                LazyColumn(
                    modifier = Modifier.fillMaxWidth().heightIn(max = 430.dp),
                    verticalArrangement = Arrangement.spacedBy(Space.xs),
                ) {
                    items(candidates, key = { "${it.item.sourceKey}#${it.item.id}" }) { candidate ->
                        val key = "${candidate.item.sourceKey}#${candidate.item.id}"
                        val validating = validatingKey == key
                        val failed = key in failedKeys
                        val enabled = !validating && !failed && validatingKey == null
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(Radius.md))
                                .background(colors.surfaceElevated)
                                .border(1.dp, colors.hairline, RoundedCornerShape(Radius.md))
                                .focusRing(RoundedCornerShape(Radius.md), scaleOnFocus = false)
                                .then(
                                    if (candidate === firstCandidate) {
                                        Modifier.focusRequester(firstFocus)
                                    } else {
                                        Modifier
                                    }
                                )
                                .clickable(enabled = enabled) { onPick(candidate.item) }
                                .padding(horizontal = Space.md, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = candidate.item.title,
                                    style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.SemiBold),
                                    color = if (failed) colors.textTertiary else colors.textPrimary,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                val meta = listOfNotNull(
                                    candidate.item.siteName ?: candidate.item.sourceKey,
                                    candidate.item.year?.takeIf { it.isNotBlank() },
                                    candidate.item.remarks?.takeIf { it.isNotBlank() },
                                ).joinToString(" · ")
                                Spacer(Modifier.width(Space.xs))
                                Text(
                                    text = meta,
                                    style = MaterialTheme.typography.labelSmall,
                                    color = colors.textTertiary,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                            Spacer(Modifier.width(Space.sm))
                            Text(
                                text = when {
                                    validating -> "验证详情中…"
                                    failed -> "无可用线路"
                                    candidate.exact -> "同名"
                                    else -> "相似"
                                },
                                style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                                color = when {
                                    failed -> colors.textTertiary
                                    candidate.exact -> colors.brand
                                    else -> colors.textSecondary
                                },
                            )
                        }
                    }
                }
            }
            Spacer(Modifier.height(Space.sm))
            Text(
                text = "选中后会先验证候选详情；验证通过才会切换，并尽量恢复原线路、集数与进度。",
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
            )
        }
    }
}
