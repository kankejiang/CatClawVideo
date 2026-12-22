package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.catclaw.video.data.douban.DoubanApi
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.components.PosterCard
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 豆瓣年度热门（移植 TVBox UserFragment 的「年度热门」）。
 *
 * <p>海报来自豆瓣公开接口；点击不是直接播放，而是带着片名去搜索页立即搜索，
 * 到本地订阅里找真正能播的源——和 TVBox 的行为一致。</p>
 */
@Composable
internal fun DoubanHotSection(
    videos: List<DoubanApi.HotVideo>,
    loading: Boolean,
    onPick: (String) -> Unit,
) {
    if (!loading && videos.isEmpty()) return
    val colors = CatClaw.colors
    Column(verticalArrangement = Arrangement.spacedBy(Space.sm)) {
        Row(verticalAlignment = Alignment.Bottom) {
            Text(
                text = "豆瓣年度热门",
                style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
            )
            Spacer(Modifier.width(Space.sm))
            Text(
                text = "DOUBAN",
                style = MaterialTheme.typography.labelSmall.copy(fontFamily = FontFamily.Monospace),
                color = colors.textTertiary,
            )
            Spacer(Modifier.weight(1f))
            if (loading) {
                Text(
                    text = "加载中…",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        // 豆瓣接口偶发重复条目；url/标题当 Lazy key，重复会直接崩进程
        val uniqueVideos = videos.distinctBy { it.url.ifBlank { it.title } }
        LazyRow(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
            if (uniqueVideos.isEmpty()) {
                items(6) { index ->
                    Box(
                        modifier = Modifier
                            .width(112.dp)
                            .aspectRatio(Sizes.posterAspect)
                            .clip(CatClawShape.card)
                            .background(colors.surface),
                    )
                }
            } else {
                items(uniqueVideos, key = { it.url.ifBlank { it.title } }) { video ->
                    PosterCard(
                        item = VodItem(
                            id = video.url.ifBlank { video.title },
                            sourceKey = "douban",
                            title = video.title,
                            cover = video.cover,
                            score = video.rate.toDoubleOrNull() ?: 0.0,
                        ),
                        onClick = { onPick(video.title) },
                        modifier = Modifier.width(112.dp),
                    )
                }
            }
        }
    }
}
