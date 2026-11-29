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
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PlayArrow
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
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil.compose.AsyncImage
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawShape
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space

/**
 * 区块标题（「继续观看」「片库」）。
 * 标题后跟一个等宽英文小字（CONTINUE / LIBRARY），右侧是可选的文字动作。
 */
@Composable
fun SectionHeader(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    kicker: String? = null,
    actionText: String? = null,
    onAction: (() -> Unit)? = null,
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.Bottom) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
                    color = CatClaw.colors.textPrimary,
                )
                if (!kicker.isNullOrBlank()) {
                    Spacer(Modifier.width(Space.sm))
                    Text(
                        text = kicker.uppercase(),
                        style = MaterialTheme.typography.labelSmall.copy(
                            fontFamily = FontFamily.Monospace,
                            letterSpacing = 1.6.sp,
                        ),
                        color = CatClaw.colors.textTertiary,
                        modifier = Modifier.padding(bottom = 2.dp),
                    )
                }
            }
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
 * 海报卡（原型样式：封面铺满 + 底部渐变 + 标题压在封面上）。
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
    val sub = listOfNotNull(
        item.year?.takeIf { it.isNotBlank() },
        item.remarks?.takeIf { it.isNotBlank() },
    ).joinToString(" · ")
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
                .background(colors.surfaceElevated)
                .border(1.dp, colors.hairline, CatClawShape.poster),
        ) {
            CoverImage(
                url = item.cover,
                contentDescription = item.title,
                modifier = Modifier.fillMaxSize(),
            )
            // 底部压暗：保证压在封面上的标题可读
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.verticalGradient(
                            0f to Color.Transparent,
                            0.42f to Color.Transparent,
                            1f to Color.Black.copy(alpha = 0.9f),
                        )
                    ),
            )
            if (item.score > 0) {
                Text(
                    text = formatScore(item.score),
                    style = MaterialTheme.typography.labelSmall.copy(
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.Bold,
                    ),
                    color = colors.brandSecondary,
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(6.dp)
                        .clip(RoundedCornerShape(5.dp))
                        .background(Color.Black.copy(alpha = 0.72f))
                        .padding(horizontal = 6.dp, vertical = 1.dp),
                )
            }
            if (!item.remarks.isNullOrBlank()) {
                Text(
                    text = item.remarks,
                    style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                    color = colors.onBrand,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(6.dp)
                        .clip(RoundedCornerShape(5.dp))
                        .background(colors.brand.copy(alpha = 0.92f))
                        .padding(horizontal = 5.dp, vertical = 1.dp),
                )
            }
            Column(
                modifier = Modifier
                    .align(Alignment.BottomStart)
                    .padding(horizontal = 8.dp, vertical = 7.dp),
            ) {
                Text(
                    text = item.title,
                    style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                    color = Color.White,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                val meta = if (showSource && !item.siteName.isNullOrBlank()) {
                    listOf(item.siteName, sub).filter { it.isNotBlank() }.joinToString(" · ")
                } else {
                    sub
                }
                if (meta.isNotBlank()) {
                    Text(
                        text = meta,
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White.copy(alpha = 0.72f),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
        }
    }
}

/**
 * 「继续观看」卡：16:9 缩略图 + 集名/进度 + 底部进度条。
 * 缩略图没有真实截图（数据层只有封面），用封面裁切模拟，另加播放圆点。
 */
@Composable
fun ContinueCard(
    row: VideoDatabase.HistoryRow,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val colors = CatClaw.colors
    val fraction = if (row.durationMs > 0) {
        (row.positionMs.toFloat() / row.durationMs).coerceIn(0f, 1f)
    } else {
        0f
    }
    Column(
        modifier = modifier
            .width(216.dp)
            .clip(CatClawShape.card)
            .background(colors.surface)
            .border(1.dp, colors.hairline, CatClawShape.card)
            .focusRing(CatClawShape.card)
            .clickableNoRipple(onClick),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(Sizes.backdropAspect)
                .background(colors.surfaceElevated),
        ) {
            CoverImage(
                url = row.cover,
                contentDescription = row.title,
                modifier = Modifier.fillMaxSize(),
            )
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(
                        Brush.verticalGradient(
                            0.4f to Color.Transparent,
                            1f to Color.Black.copy(alpha = 0.55f),
                        )
                    ),
            )
            Box(
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(8.dp)
                    .size(28.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(Color.White.copy(alpha = 0.92f)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    Icons.Default.PlayArrow,
                    contentDescription = null,
                    tint = Color(0xFF0B0D13),
                    modifier = Modifier.size(16.dp),
                )
            }
        }
        Column(modifier = Modifier.padding(start = 10.dp, end = 10.dp, top = 8.dp, bottom = 10.dp)) {
            Text(
                text = row.title,
                style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.Bold),
                color = colors.textPrimary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Spacer(Modifier.height(3.dp))
            Row {
                Text(
                    text = row.episodeName?.takeIf { it.isNotBlank() } ?: "正片",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    text = "已看 ${(fraction * 100).toInt()}%",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                )
            }
            Spacer(Modifier.height(7.dp))
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(3.dp)
                    .clip(RoundedCornerShape(Radius.pill))
                    .background(Color.White.copy(alpha = 0.12f)),
            ) {
                if (fraction > 0f) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(fraction)
                            .fillMaxHeight()
                            .background(
                                Brush.horizontalGradient(
                                    listOf(colors.brand, colors.brandSecondary),
                                )
                            ),
                    )
                }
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

/**
 * 剧集短标签：优先保留「第N集 / EPN」，普通短名原样显示；
 * 长文件名（如 "[492MB] 431 4K.mkv"）退化为序号，避免选集格子被撑爆。
 */
internal fun episodeLabel(name: String, index: Int): String {
    val raw = name.trim()
    if (raw.isEmpty()) return "${index + 1}"
    if (raw.length <= 6) return raw
    Regex("第\\s*\\d+\\s*集").find(raw)?.let { return it.value.replace(" ", "") }
    Regex("(?i)EP\\s*\\d+").find(raw)?.let { return it.value.replace(" ", "") }
    return "${index + 1}"
}
