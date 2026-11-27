package com.catclaw.video.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.outlined.Movie
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil.compose.AsyncImage
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 区块标题（「继续观看」「共 24 集」）。
 * 右侧动作是可选的文字按钮，只有确实有下一层页面时才出现。
 */
@Composable
fun SectionHeader(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    actionText: String? = null,
    onAction: (() -> Unit)? = null,
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium,
                color = CatClaw.colors.textPrimary,
            )
            if (!subtitle.isNullOrBlank()) {
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.labelSmall,
                    color = CatClaw.colors.textTertiary,
                )
            }
        }
        if (actionText != null && onAction != null) {
            GhostButton(text = actionText, onClick = onAction)
        }
    }
}

/**
 * 海报卡。
 *
 * <p>结构：2:3 封面 + 底部压暗渐变（保证角标可读）+ 两行标题。
 * 封面用 `surfaceSunken` 占位，图未加载完不会闪白。</p>
 *
 * <p>交互：按压缩到 0.97、无涟漪；遥控器聚焦时出品牌色描边。</p>
 */
@Composable
fun PosterCard(
    item: VodItem,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    showSource: Boolean = false,
) {
    val colors = CatClaw.colors
    val interaction = remember { MutableInteractionSource() }
    // 只有封面**真的加载成功**才压暗；图挂了/没图时压暗层会变成一块脏灰
    var coverLoaded by remember(item.cover) { mutableStateOf(false) }
    Column(
        modifier = modifier
            .clip(CatClawShape.card)
            .pressScale(interaction)
            .focusRing(CatClawShape.card)
            .clickable(interactionSource = interaction, indication = null, onClick = onClick),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(Sizes.posterAspect)
                .clip(CatClawShape.poster)
                .border(1.dp, colors.hairline, CatClawShape.poster),
        ) {
            CoverImage(
                url = item.cover,
                contentDescription = item.title,
                modifier = Modifier.fillMaxSize(),
                onLoadedChange = { coverLoaded = it },
            )
            // 底部压暗：角标骑在封面上都能读（仅在封面加载成功时绘制）
            if (coverLoaded) {
                Box(
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .height(44.dp)
                        .background(
                            Brush.verticalGradient(
                                listOf(Color.Transparent, Color.Black.copy(alpha = 0.66f)),
                            )
                        ),
                )
            }
            if (!item.remarks.isNullOrBlank()) {
                Text(
                    text = item.remarks,
                    style = MaterialTheme.typography.labelSmall,
                    color = if (coverLoaded) Color.White.copy(alpha = 0.92f) else colors.textTertiary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier
                        .align(Alignment.BottomStart)
                        .padding(start = 6.dp, bottom = 5.dp, end = 6.dp),
                )
            }
            if (item.score > 0) {
                Row(
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(5.dp)
                        .clip(RoundedCornerShape(Radius.xs))
                        .background(Color.Black.copy(alpha = 0.55f))
                        .padding(horizontal = 4.dp, vertical = 1.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(
                        Icons.Default.Star,
                        contentDescription = null,
                        tint = colors.rating,
                        modifier = Modifier.size(9.dp),
                    )
                    Spacer(Modifier.width(2.dp))
                    Text(
                        text = formatScore(item.score),
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.rating,
                    )
                }
            }
        }
        Text(
            text = item.title,
            style = MaterialTheme.typography.bodySmall,
            color = colors.textPrimary,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 6.dp, start = 2.dp, end = 2.dp),
        )
        if (showSource && !item.siteName.isNullOrBlank()) {
            Text(
                text = item.siteName,
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = 1.dp, start = 2.dp, end = 2.dp),
            )
        }
    }
}

/**
 * 「继续观看」卡：16:9 缩略图 + 进度条。
 *
 * <p>缩略图没有真实截图（数据层只有封面），所以用封面裁切 + 深色蒙版模拟动图感，
 * 并把剧集名与进度压在上面 —— 用户要的信息是「看到哪」，不是「封面好不好看」。</p>
 */
@Composable
fun ContinueCard(
    row: VideoDatabase.HistoryRow,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val interaction = remember { MutableInteractionSource() }
    var coverLoaded by remember(row.cover) { mutableStateOf(false) }
    Column(
        modifier = modifier
            .width(196.dp)
            .clip(CatClawShape.card)
            .pressScale(interaction)
            .clickable(interactionSource = interaction, indication = null, onClick = onClick),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(Sizes.backdropAspect)
                .clip(CatClawShape.poster)
                .border(1.dp, colors.hairline, CatClawShape.poster),
        ) {
            CoverImage(
                url = row.cover,
                contentDescription = row.title,
                modifier = Modifier.fillMaxSize(),
                onLoadedChange = { coverLoaded = it },
            )
            if (coverLoaded) {
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(
                            Brush.verticalGradient(
                                listOf(Color.Transparent, Color.Black.copy(alpha = 0.78f)),
                            )
                        ),
                )
            }
            Column(
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .padding(horizontal = 8.dp, vertical = 7.dp),
            ) {
                Text(
                    text = row.title,
                    style = MaterialTheme.typography.labelLarge,
                    color = if (coverLoaded) Color.White else colors.textPrimary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                val line = buildString {
                    row.episodeName?.takeIf { it.isNotBlank() }?.let { append(it) }
                    if (row.durationMs > 0) {
                        if (isNotEmpty()) append(" · ")
                        append(formatPosition(row.positionMs))
                        append(" / ")
                        append(formatPosition(row.durationMs))
                    }
                }
                if (line.isNotEmpty()) {
                    Text(
                        text = line,
                        style = MaterialTheme.typography.labelSmall,
                        color = if (coverLoaded) Color.White.copy(alpha = 0.78f) else colors.textSecondary,
                        maxLines = 1,
                    )
                }
            }
            if (row.durationMs > 0) {
                val fraction = (row.positionMs.toFloat() / row.durationMs).coerceIn(0f, 1f)
                LinearProgressIndicator(
                    progress = { fraction },
                    modifier = Modifier
                        .align(Alignment.BottomCenter)
                        .fillMaxWidth()
                        .height(2.dp),
                    color = colors.brand,
                    trackColor = if (coverLoaded) Color.White.copy(alpha = 0.22f) else colors.surfaceElevated,
                )
            }
        }
    }
}

/** 列表行用的竖版缩略图（我的页 / 站点行）。 */
@Composable
fun PosterThumb(
    cover: String?,
    modifier: Modifier = Modifier,
    width: androidx.compose.ui.unit.Dp = 52.dp,
) {
    CoverImage(
        url = cover,
        contentDescription = null,
        modifier = modifier
            .width(width)
            .aspectRatio(Sizes.posterAspect)
            .clip(CatClawShape.poster)
            .border(1.dp, CatClaw.colors.hairline, CatClawShape.poster),
    )
}

/**
 * 封面：占位图标 + 网络图。
 *
 * <p>真实片源的 `vod_pic` 有三种异常：空串、协议相对地址 `//host/x.jpg`、
 * 以及防盗链 403。空串会让卡片变成一块纯黑方块，看起来像坏了；
 * 这里统一给一个低透明度的胶片图标兜底，并在渲染前把 `//` 补成 `https:`。</p>
 */
@Composable
fun CoverImage(
    url: String?,
    contentDescription: String?,
    modifier: Modifier = Modifier,
    contentScale: ContentScale = ContentScale.Crop,
    placeholderSize: androidx.compose.ui.unit.Dp = 26.dp,
    onLoadedChange: (Boolean) -> Unit = {},
) {
    val colors = CatClaw.colors
    val spec = remember(url) { parseCoverSpec(url) }
    val context = androidx.compose.ui.platform.LocalContext.current
    val request = remember(spec) {
        spec?.let {
            coil.request.ImageRequest.Builder(context)
                .data(it.url)
                .apply {
                    var hasUserAgent = false
                    it.headers.forEach { (key, value) ->
                        setHeader(key, value)
                        if (key.equals("User-Agent", ignoreCase = true)) hasUserAgent = true
                    }
                    // 没声明 UA 时才补浏览器 UA：图床按 UA 拒绝空 UA 的请求
                    if (!hasUserAgent) setHeader("User-Agent", COVER_USER_AGENT)
                }
                .crossfade(160)
                .build()
        }
    }
    Box(
        modifier = modifier.background(colors.surfaceSunken),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = Icons.Outlined.Movie,
            contentDescription = null,
            tint = colors.textTertiary.copy(alpha = 0.4f),
            modifier = Modifier.size(placeholderSize),
        )
        if (request != null) {
            AsyncImage(
                model = request,
                contentDescription = contentDescription,
                contentScale = contentScale,
                modifier = Modifier.fillMaxSize(),
                // 加载失败/未完成时保持占位图，并让调用方据此决定是否叠加压暗层
                onLoading = { onLoadedChange(false) },
                onSuccess = { onLoadedChange(true) },
                onError = { result ->
                    android.util.Log.w(
                        "CatClawCover",
                        "封面加载失败：${result.result.throwable.message} :: ${spec?.url}",
                    )
                    onLoadedChange(false)
                },
            )
        }
    }
}

private const val COVER_USER_AGENT =
    "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36"

/**
 * 封面地址 + 请求头。
 *
 * <p>TVBox 的爬虫会在 `vod_pic` 后面追加 `@Referer=…@User-Agent=…`，用来过图床防盗链
 * （豆瓣图床无 Referer 直接 418）。宿主侧必须把它拆成真正的 HTTP 头，否则整串会被当成
 * URL 路径 —— 表现就是「所有封面都加载失败」。</p>
 */
internal data class CoverSpec(val url: String, val headers: Map<String, String>)

/** 只把已知的 `@Key=` 当分隔符，避免误伤 URL 里合法的 `@`。 */
private val COVER_HEADER_MARKER =
    Regex("@(?i)(Referer|User-Agent|Cookie|Origin|Accept)=")

internal fun parseCoverSpec(raw: String?): CoverSpec? {
    val value = raw?.trim().orEmpty()
    if (value.isEmpty()) return null
    val normalized = if (value.startsWith("//")) "https:$value" else value
    val marker = COVER_HEADER_MARKER.find(normalized)
        ?: return CoverSpec(normalized, emptyMap())

    val url = normalized.substring(0, marker.range.first)
    val headers = LinkedHashMap<String, String>()
    for (part in normalized.substring(marker.range.first + 1).split("@")) {
        val idx = part.indexOf('=')
        if (idx <= 0) continue
        val key = part.substring(0, idx).trim()
        val v = part.substring(idx + 1).trim()
        if (key.isNotEmpty() && v.isNotEmpty()) headers[key] = v
    }
    return CoverSpec(url, headers)
}

/** 通用面板容器：surface + 1dp 发丝边 + 14dp 圆角。 */
@Composable
fun Panel(
    modifier: Modifier = Modifier,
    shape: androidx.compose.ui.graphics.Shape = CatClawShape.card,
    content: @Composable androidx.compose.foundation.layout.ColumnScope.() -> Unit,
) {
    Column(
        modifier = modifier
            .clip(shape)
            .background(CatClaw.colors.surface)
            .border(1.dp, CatClaw.colors.hairline, shape)
            .padding(Space.lg),
        content = content,
    )
}

private fun formatScore(score: Double): String =
    if (score >= 10) "10" else String.format("%.1f", score)

private fun formatPosition(ms: Long): String {
    val total = (ms / 1000).coerceAtLeast(0)
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%02d:%02d".format(m, s)
}

internal fun episodeLabel(name: String, index: Int): String =
    name.ifBlank { "第${index + 1}集" }
