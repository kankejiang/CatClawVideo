package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.FavoriteBorder
import androidx.compose.material3.AssistChip
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil.compose.AsyncImage
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.ui.theme.CatClawSurface
import kotlinx.coroutines.launch

/**
 * 详情页：信息 + 线路选择 + 剧集网格。
 * 对应 MAUI 版 `WatchPage` 的详情部分（原版把详情与播放合并在一个 3633 行页面里，
 * 这里拆成详情 + 播放两页，职责更清晰）。
 */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun DetailScreen(
    container: AppContainer,
    item: VodItem,
    onBack: () -> Unit,
    onPlay: (VodItem, VodPlaySource, VodEpisode, Int) -> Unit,
) {
    var sources by remember { mutableStateOf<List<VodPlaySource>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    var selectedSource by remember { mutableIntStateOf(0) }
    var favorite by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    LaunchedEffect(item.sourceKey, item.id) {
        loading = true
        message = null
        favorite = container.db.isFavorite(item.sourceKey, item.id)
        // 先在已解析站点里找到这个 item 对应的站点
        val site = container.sites.value.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            message = "找不到该条目所属的站点"
            loading = false
            return@LaunchedEffect
        }
        // 优先用缓存（从首页进来时不会有，但同片再次进入可省一次请求）
        val cached = container.cachedPlaySources("${item.sourceKey}#${item.id}")
        sources = cached ?: runCatching { container.repo.getPlaySources(site, item) }
            .getOrElse {
                message = "拉取详情失败：${it.message}"
                emptyList()
            }
        if (cached == null && sources.isNotEmpty()) {
            container.cachePlaySources("${item.sourceKey}#${item.id}", sources)
        }
        if (sources.isEmpty() && message == null) {
            message = "该站点没有返回可播放线路"
        }
        loading = false
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(item.title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "返回")
                    }
                },
                actions = {
                    IconButton(
                        onClick = {
                            if (favorite) {
                                container.db.removeFavorite(item.sourceKey, item.id)
                            } else {
                                container.db.addFavorite(item)
                            }
                            favorite = !favorite
                        }
                    ) {
                        Icon(
                            if (favorite) Icons.Default.Favorite else Icons.Default.FavoriteBorder,
                            contentDescription = "收藏",
                        )
                    }
                },
            )
        }
    ) { padding ->
        Column(modifier = Modifier.fillMaxSize().padding(padding)) {
            // 头部信息
            Row(modifier = Modifier.fillMaxWidth().padding(12.dp)) {
                Box(
                    modifier = Modifier
                        .width(108.dp)
                        .aspectRatio(2f / 3f)
                        .clip(RoundedCornerShape(8.dp))
                        .background(CatClawSurface),
                ) {
                    if (!item.cover.isNullOrBlank()) {
                        AsyncImage(
                            model = item.cover,
                            contentDescription = null,
                            contentScale = ContentScale.Crop,
                            modifier = Modifier.fillMaxSize(),
                        )
                    }
                }
                Spacer(Modifier.width(12.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(item.title, style = MaterialTheme.typography.titleMedium, maxLines = 2)
                    Spacer(Modifier.height(4.dp))
                    val meta = listOfNotNull(item.year, item.area, item.category).joinToString(" · ")
                    if (meta.isNotEmpty()) {
                        Text(
                            meta,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurface.copy(alpha = 0.7f),
                        )
                    }
                    item.remarks?.let {
                        Spacer(Modifier.height(2.dp))
                        Text(it, style = MaterialTheme.typography.bodySmall)
                    }
                    item.siteName?.let {
                        Spacer(Modifier.height(2.dp))
                        Text(
                            "来源：$it",
                            style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.onSurface.copy(alpha = 0.55f),
                        )
                    }
                }
            }

            when {
                loading -> Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator()
                }
                message != null -> CenterMessage(message!!)
                else -> {
                    // 线路选择
                    if (sources.size > 1) {
                        FlowRow(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            sources.forEachIndexed { idx, src ->
                                FilterChip(
                                    selected = idx == selectedSource,
                                    onClick = { selectedSource = idx },
                                    label = { Text(src.name, maxLines = 1) },
                                )
                            }
                        }
                    }

                    val current = sources.getOrNull(selectedSource)
                    if (current != null) {
                        Text(
                            "共 ${current.episodes.size} 集",
                            style = MaterialTheme.typography.labelSmall,
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                        )
                        LazyColumn(
                            modifier = Modifier.fillMaxSize(),
                            contentPadding = androidx.compose.foundation.layout.PaddingValues(
                                start = 12.dp, end = 12.dp, bottom = 24.dp
                            ),
                        ) {
                            item {
                                FlowRow(
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                    verticalArrangement = Arrangement.spacedBy(8.dp),
                                ) {
                                    current.episodes.forEachIndexed { epIdx, ep ->
                                        AssistChip(
                                            onClick = { onPlay(item, current, ep, epIdx) },
                                            label = {
                                                Text(
                                                    ep.name.ifBlank { "第${epIdx + 1}集" },
                                                    maxLines = 1,
                                                )
                                            },
                                        )
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
