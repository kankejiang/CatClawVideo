package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PlaylistPlay
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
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
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil.compose.AsyncImage
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.ui.theme.CatClawSurface
import kotlinx.coroutines.launch

/**
 * 首页：顶部站点切换 + 分类 chips + 海报墙。
 * 对应 MAUI 版 `HomePage`（海报墙与分类三层焦点体系，这版用触摸/方向键通用的 Compose 实现）。
 */
@Composable
fun HomeScreen(
    container: AppContainer,
    onOpenSettings: () -> Unit,
    onOpenSearch: () -> Unit,
    onOpenLibrary: () -> Unit,
    onOpenItem: (VodItem) -> Unit,
) {
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val categories by container.categories.collectAsStateWithLifecycle()
    val loading by container.loading.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()

    var selectedCategory by remember { mutableStateOf<VodCategory?>(null) }
    var items by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var itemsLoading by remember { mutableStateOf(false) }
    var loadingMore by remember { mutableStateOf(false) }
    var hasMore by remember { mutableStateOf(false) }
    var page by remember { mutableStateOf(1) }
    val scope = rememberCoroutineScope()

    /** 拉第一页：有分类走分类，分类为空或拉不到内容时退到首页推荐。 */
    suspend fun loadFirstPage(
        site: com.catclaw.video.data.model.VodSite,
        cat: VodCategory?,
    ): List<VodItem> {
        if (cat != null) {
            val got = runCatching { container.repo.getItems(site, cat, 1) }.getOrDefault(emptyList())
            if (got.isNotEmpty()) return got
        }
        // 分类为空 / 拉不到 → 首页推荐（实测 FishCloud 的 homeContent.list 有 50KB）
        return runCatching { container.repo.getHomeRecommend(site) }.getOrDefault(emptyList())
    }

    // 分类变化 → 拉第一页
    LaunchedEffect(categories, currentSite?.key) {
        val site = currentSite ?: return@LaunchedEffect
        val cat = selectedCategory ?: categories.firstOrNull()
        selectedCategory = cat
        itemsLoading = true
        page = 1
        hasMore = true
        items = loadFirstPage(site, cat)
        hasMore = items.isNotEmpty() && cat != null
        container.rememberItems(items)
        itemsLoading = false
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        TopBar(
            // 站点名在上方 chips 里已经展示，标题固定用应用名，避免两行重复
            title = "猫爪影视",
            onOpenSettings = onOpenSettings,
            onOpenSearch = onOpenSearch,
            onOpenLibrary = onOpenLibrary,
        )

        // 站点切换
        if (sites.isNotEmpty()) {
            LazyRow(
                modifier = Modifier.fillMaxWidth(),
                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                items(sites.filter { it.playable }, key = { it.key }) { site ->
                    FilterChip(
                        selected = site.key == currentSite?.key,
                        onClick = { scope.launch { container.selectSite(site) } },
                        label = { Text(site.name, maxLines = 1) },
                    )
                }
            }
        }

        // 分类
        if (categories.isNotEmpty()) {
            LazyRow(
                modifier = Modifier.fillMaxWidth(),
                contentPadding = PaddingValues(horizontal = 12.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                items(categories, key = { it.id }) { cat ->
                    FilterChip(
                        selected = cat.id == selectedCategory?.id,
                        onClick = {
                            selectedCategory = cat
                            scope.launch {
                                val site = currentSite ?: return@launch
                                itemsLoading = true
                                page = 1
                                hasMore = true
                                items = loadFirstPage(site, cat)
                                hasMore = items.isNotEmpty()
                                container.rememberItems(items)
                                itemsLoading = false
                            }
                        },
                        label = { Text(cat.name, maxLines = 1) },
                    )
                }
            }
        }

        Box(modifier = Modifier.fillMaxSize()) {
            when {
                loading || itemsLoading -> CenterLoading()
                error != null -> CenterMessage(error!!)
                items.isEmpty() -> CenterMessage(
                    if (sites.isEmpty()) "还没有片源\n点右上角设置添加订阅地址" else "该分类暂无内容"
                )
                else -> PosterGrid(
                    items = items,
                    loadingMore = loadingMore,
                    hasMore = hasMore,
                    onLoadMore = {
                        val site = currentSite ?: return@PosterGrid
                        val cat = selectedCategory
                        if (loadingMore || !hasMore || site == null) return@PosterGrid
                        scope.launch {
                            loadingMore = true
                            val next = page + 1
                            val got = runCatching {
                                container.repo.getItems(site, cat!!, next)
                            }.getOrDefault(emptyList())
                            // 去重追加（部分源翻页会重复返回上一页）
                            val existing = items.mapTo(HashSet()) { "${it.sourceKey}#${it.id}" }
                            val fresh = got.filter { "${it.sourceKey}#${it.id}" !in existing }
                            if (fresh.isNotEmpty()) {
                                items = items + fresh
                                page = next
                                container.rememberItems(items)
                            }
                            // 没有新内容或本页不满一屏就停止翻页
                            hasMore = fresh.isNotEmpty() && got.isNotEmpty()
                            loadingMore = false
                        }
                    },
                    onOpenItem = onOpenItem,
                )
            }
        }
    }
}

@Composable
private fun TopBar(
    title: String,
    onOpenSettings: () -> Unit,
    onOpenSearch: () -> Unit,
    onOpenLibrary: () -> Unit,
) {
    Row(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = title,
            style = MaterialTheme.typography.titleLarge,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.weight(1f),
        )
        IconButton(onClick = onOpenLibrary) {
            Icon(Icons.Default.PlaylistPlay, contentDescription = "我的")
        }
        IconButton(onClick = onOpenSearch) {
            Icon(Icons.Default.Search, contentDescription = "搜索")
        }
        IconButton(onClick = onOpenSettings) {
            Icon(Icons.Default.Settings, contentDescription = "源配置")
        }
    }
}

@Composable
private fun PosterGrid(
    items: List<VodItem>,
    loadingMore: Boolean,
    hasMore: Boolean,
    onLoadMore: () -> Unit,
    onOpenItem: (VodItem) -> Unit,
) {
    val gridState = androidx.compose.foundation.lazy.grid.rememberLazyGridState()

    // 滚到接近底部自动加载下一页（提前 6 行触发，避免用户看到空白等待）
    androidx.compose.runtime.LaunchedEffect(gridState.layoutInfo.visibleItemsInfo.lastOrNull()?.index, hasMore, loadingMore) {
        val last = gridState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: return@LaunchedEffect
        val total = gridState.layoutInfo.totalItemsCount
        if (hasMore && !loadingMore && total > 0 && last >= total - 6) {
            onLoadMore()
        }
    }

    LazyVerticalGrid(
        state = gridState,
        columns = GridCells.Adaptive(minSize = 108.dp),
        contentPadding = PaddingValues(12.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        items(items, key = { "${it.sourceKey}#${it.id}" }) { item ->
            PosterCard(item = item, onClick = { onOpenItem(item) })
        }
        if (loadingMore) {
            item(span = { androidx.compose.foundation.lazy.grid.GridItemSpan(maxLineSpan) }) {
                Box(
                    modifier = Modifier.fillMaxWidth().padding(16.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    CircularProgressIndicator(modifier = Modifier.size(24.dp), strokeWidth = 2.dp)
                }
            }
        }
    }
}

@Composable
fun PosterCard(item: VodItem, onClick: () -> Unit) {
    Column(
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(CatClawSurface)
            .then(Modifier.fillMaxWidth())
            .clickableNoRipple(onClick),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(2f / 3f)
                .clip(RoundedCornerShape(8.dp))
                .background(CatClawSurface),
        ) {
            if (!item.cover.isNullOrBlank()) {
                AsyncImage(
                    model = item.cover,
                    contentDescription = item.title,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxSize(),
                )
            }
            if (!item.remarks.isNullOrBlank()) {
                Text(
                    text = item.remarks!!,
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier
                        .align(Alignment.BottomEnd)
                        .background(MaterialTheme.colorScheme.background.copy(alpha = 0.75f))
                        .padding(horizontal = 4.dp, vertical = 1.dp),
                )
            }
        }
        Text(
            text = item.title,
            style = MaterialTheme.typography.bodySmall,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 6.dp, vertical = 4.dp),
        )
    }
}

@Composable
fun CenterLoading() {
    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        CircularProgressIndicator()
    }
}

@Composable
fun CenterMessage(text: String) {
    Box(modifier = Modifier.fillMaxSize().padding(24.dp), contentAlignment = Alignment.Center) {
        Text(
            text = text,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurface.copy(alpha = 0.75f),
        )
    }
}

/** 去掉水波纹的点击（影视类大列表更贴近原生 TV 端手感）。 */
fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier =
    this.clickable(
        interactionSource = null,
        indication = null,
        onClick = onClick,
    )
