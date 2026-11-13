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
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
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
    var page by remember { mutableStateOf(1) }
    val scope = rememberCoroutineScope()

    // 分类变化 → 拉第一页
    LaunchedEffect(categories, currentSite?.key) {
        val site = currentSite ?: return@LaunchedEffect
        val cat = selectedCategory ?: categories.firstOrNull() ?: return@LaunchedEffect
        selectedCategory = cat
        itemsLoading = true
        page = 1
        items = runCatching { container.repo.getItems(site, cat, 1) }.getOrDefault(emptyList())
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
                                items = runCatching {
                                    container.repo.getItems(site, cat, 1)
                                }.getOrDefault(emptyList())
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
                else -> PosterGrid(items = items, onOpenItem = onOpenItem)
            }
        }
    }
}

@Composable
private fun TopBar(title: String, onOpenSettings: () -> Unit, onOpenSearch: () -> Unit) {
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
        IconButton(onClick = onOpenSearch) {
            Icon(Icons.Default.Search, contentDescription = "搜索")
        }
        IconButton(onClick = onOpenSettings) {
            Icon(Icons.Default.Settings, contentDescription = "源配置")
        }
    }
}

@Composable
private fun PosterGrid(items: List<VodItem>, onOpenItem: (VodItem) -> Unit) {
    LazyVerticalGrid(
        columns = GridCells.Adaptive(minSize = 108.dp),
        contentPadding = PaddingValues(12.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        items(items, key = { "${it.sourceKey}#${it.id}" }) { item ->
            PosterCard(item = item, onClick = { onOpenItem(item) })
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
