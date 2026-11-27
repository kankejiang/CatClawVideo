package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.FilterList
import androidx.compose.material.icons.filled.Movie
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.ContinueCard
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.FilterSheet
import com.catclaw.video.ui.components.FooterStatus
import com.catclaw.video.ui.components.PosterCard
import com.catclaw.video.ui.components.PosterGridSkeleton
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.SitePickerSheet
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.posterColumns
import com.catclaw.video.ui.theme.rememberWidthClass
import kotlinx.coroutines.withContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/**
 * 首页。
 *
 * <p>信息层级（从上到下）：品牌 + 当前片源 → 继续观看 → 分类 → 海报墙。
 * 片源切换收进右上角弹层（真实订阅有 100+ 站，横向芯片放不下），
 * 分类保留横向芯片，因为它通常只有十几个且切换频繁。</p>
 *
 * <p>状态：首屏骨架 / 空订阅 / 无可用站点 / 加载失败 / 空分类 / 正常内容，
 * 六种都有独立视图，不会出现「白屏 + 一句话」。</p>
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(
    container: AppContainer,
    bottomBar: @Composable () -> Unit,
    onOpenItem: (VodItem) -> Unit,
    onOpenSettings: () -> Unit,
    onOpenHistory: () -> Unit,
) {
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val categories by container.categories.collectAsStateWithLifecycle()
    val loading by container.loading.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()

    var selectedCategoryId by remember { mutableStateOf<String?>(null) }
    var items by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var itemsLoading by remember { mutableStateOf(false) }
    var loadingMore by remember { mutableStateOf(false) }
    var hasMore by remember { mutableStateOf(false) }
    var page by remember { mutableIntStateOf(1) }
    var refreshing by remember { mutableStateOf(false) }
    var showSitePicker by remember { mutableStateOf(false) }
    var showFilterSheet by remember { mutableStateOf(false) }
    /** 每个分类各自记住自己的筛选条件（TVBox 也是按分类保存的）。 */
    var filtersByCategory by remember { mutableStateOf<Map<String, Map<String, String>>>(emptyMap()) }
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }

    val scope = rememberCoroutineScope()
    val widthClass = rememberWidthClass()
    val columns = widthClass.posterColumns
    val gridState = rememberLazyGridState()

    val selectedCategory = categories.firstOrNull { it.id == selectedCategoryId }
    val currentFilters: Map<String, String> =
        selectedCategoryId?.let { filtersByCategory[it] }.orEmpty()
    val filterGroups = selectedCategory?.filters.orEmpty()

    suspend fun fetchFirstPage(
        site: VodSite,
        category: VodCategory?,
        filter: Map<String, String> = emptyMap(),
    ): List<VodItem> {
        if (category != null) {
            val got = runCatching { container.repo.getItems(site, category, 1, filter) }
                .getOrDefault(emptyList())
            if (got.isNotEmpty()) return got
        }
        // 分类为空 / 拉不到内容 → 首页推荐（实测 FishCloud：class 为空、list 有 50KB）
        return runCatching { container.repo.getHomeRecommend(site) }.getOrDefault(emptyList())
    }

    suspend fun loadMore() {
        val site = currentSite ?: return
        val category = categories.firstOrNull { it.id == selectedCategoryId } ?: return
        loadingMore = true
        try {
            val next = page + 1
            val got = runCatching { container.repo.getItems(site, category, next, currentFilters) }
                .getOrDefault(emptyList())
            // 去重追加：部分源翻页会重复返回上一页
            val existing = items.mapTo(HashSet()) { "${it.sourceKey}#${it.id}" }
            val fresh = got.filter { "${it.sourceKey}#${it.id}" !in existing }
            if (fresh.isNotEmpty()) {
                items = items + fresh
                page = next
                container.rememberItems(items)
            }
            hasMore = fresh.isNotEmpty()
        } finally {
            loadingMore = false
        }
    }

    suspend fun loadHistory() {
        history = container.recentHistory(8)
    }

    suspend fun refreshAll() {
        val site = currentSite ?: return
        refreshing = true
        try {
            if (categories.isEmpty()) runCatching { container.selectSite(site) }
            val cat = container.categories.value
                .firstOrNull { it.id == selectedCategoryId }
                ?: container.categories.value.firstOrNull()
            val fresh = fetchFirstPage(site, cat, currentFilters)
            items = fresh
            page = 1
            hasMore = fresh.isNotEmpty() && cat != null
            container.rememberItems(fresh)
            loadHistory()
        } finally {
            refreshing = false
        }
    }

    // 分类/站点/筛选变化 → 重拉第一页
    LaunchedEffect(categories, currentSite?.key, selectedCategoryId, currentFilters) {
        val site = currentSite ?: return@LaunchedEffect
        val cat = categories.firstOrNull { it.id == selectedCategoryId } ?: categories.firstOrNull()
        selectedCategoryId = cat?.id
        itemsLoading = true
        page = 1
        try {
            val fresh = fetchFirstPage(site, cat, currentFilters)
            items = fresh
            hasMore = fresh.isNotEmpty() && cat != null
            container.rememberItems(fresh)
        } finally {
            itemsLoading = false
        }
    }

    // 从播放页返回时刷新「继续观看」
    var resumeTick by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { resumeTick++ }
    LaunchedEffect(resumeTick) { loadHistory() }

    CatClawScreen(
        topBar = {
            HomeTopBar(
                siteName = currentSite?.name,
                siteCount = sites.count { it.playable },
                filterAvailable = filterGroups.isNotEmpty(),
                activeFilterCount = currentFilters.size,
                onFilter = { showFilterSheet = true },
                onSwitchSite = { showSitePicker = true },
                onSettings = onOpenSettings,
            )
        },
        bottomBar = bottomBar,
    ) {
        when {
            // 首次进入且没有订阅：直接给「添加订阅」的主动作
            sites.isEmpty() && !loading -> {
                EmptyState(
                    icon = Icons.Default.Movie,
                    title = "还没有片源",
                    description = "添加 TVBox / 影视仓订阅地址，\n或直接粘贴 MacCMS 接口地址",
                    actionText = "添加订阅",
                    onAction = onOpenSettings,
                )
            }
            // 有订阅但全部站点不可用（JS 脚本源 / 缺少 spider 包）
            currentSite == null && !loading && sites.isNotEmpty() -> {
                EmptyState(
                    icon = Icons.Default.Movie,
                    title = "没有可用片源",
                    description = sites.firstOrNull { it.statusNote != null }?.statusNote
                        ?: "订阅里的站点当前都不可用",
                    actionText = "查看源配置",
                    onAction = onOpenSettings,
                )
            }
            else -> {
                PullToRefreshBox(
                    isRefreshing = refreshing,
                    onRefresh = { scope.launch { refreshAll() } },
                    modifier = Modifier.fillMaxSize(),
                ) {
                    LazyVerticalGrid(
                        columns = GridCells.Fixed(columns),
                        state = gridState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(
                            start = Space.screenH,
                            end = Space.screenH,
                            top = Space.xs,
                            bottom = Space.xl,
                        ),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                        verticalArrangement = Arrangement.spacedBy(14.dp),
                    ) {
                        // 继续观看
                        if (history.isNotEmpty()) {
                            item(span = { GridItemSpan(maxLineSpan) }, key = "history") {
                                Column {
                                    SectionHeader(
                                        title = "继续观看",
                                        subtitle = "共 ${history.size} 条记录",
                                        actionText = "全部",
                                        onAction = onOpenHistory,
                                    )
                                    Spacer(Modifier.height(Space.sm))
                                    LazyRow(
                                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                                        contentPadding = PaddingValues(end = Space.sm),
                                    ) {
                                        items(history, key = { "${it.sourceKey}#${it.itemId}" }) { row ->
                                            ContinueCard(
                                                row = row,
                                                onClick = {
                                                    onOpenItem(
                                                        VodItem(
                                                            id = row.itemId,
                                                            sourceKey = row.sourceKey,
                                                            title = row.title,
                                                            cover = row.cover,
                                                        )
                                                    )
                                                },
                                            )
                                        }
                                    }
                                    Spacer(Modifier.height(Space.lg))
                                }
                            }
                        }

                        // 分类
                        if (categories.isNotEmpty()) {
                            item(span = { GridItemSpan(maxLineSpan) }, key = "categories") {
                                LazyRow(
                                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                                    contentPadding = PaddingValues(bottom = Space.sm),
                                ) {
                                    items(categories, key = { it.id }) { category ->
                                        CatClawChip(
                                            text = category.name,
                                            selected = category.id == selectedCategoryId,
                                            // 切换分类只改状态：拉数据统一交给上面的 LaunchedEffect，
                                            // 保证「分类 + 筛选 + 站点」永远用同一份参数
                                            onClick = { selectedCategoryId = category.id },
                                        )
                                    }
                                }
                            }
                        }

                        when {
                            itemsLoading || (loading && items.isEmpty()) -> {
                                item(span = { GridItemSpan(maxLineSpan) }, key = "skeleton") {
                                    PosterGridSkeleton(columns = columns, rows = 3)
                                }
                            }
                            items.isEmpty() && error != null -> {
                                item(span = { GridItemSpan(maxLineSpan) }, key = "error") {
                                    ErrorState(
                                        title = "内容加载失败",
                                        message = error.orEmpty(),
                                        onRetry = {
                                            scope.launch {
                                                currentSite?.let { container.selectSite(it) }
                                            }
                                        },
                                        secondaryText = "源配置",
                                        onSecondary = onOpenSettings,
                                    )
                                }
                            }
                            items.isEmpty() -> {
                                item(span = { GridItemSpan(maxLineSpan) }, key = "empty") {
                                    EmptyState(
                                        icon = Icons.Default.Movie,
                                        title = "该分类暂无内容",
                                        description = "换个分类，或在源配置里换一个站点",
                                        actionText = "切换片源",
                                        onAction = { showSitePicker = true },
                                        compact = true,
                                    )
                                }
                            }
                            else -> {
                                items(items, key = { "${it.sourceKey}#${it.id}" }) { item ->
                                    PosterCard(item = item, onClick = { onOpenItem(item) })
                                }
                                item(span = { GridItemSpan(maxLineSpan) }, key = "footer") {
                                    FooterStatus(loading = loadingMore, hasMore = hasMore)
                                }
                            }
                        }
                    }
                }
            }
        }

        if (showSitePicker) {
            SitePickerSheet(
                sites = sites,
                currentKey = currentSite?.key,
                onPick = { site ->
                    showSitePicker = false
                    if (site.key != currentSite?.key) {
                        selectedCategoryId = null
                        // 站点换了，旧筛选器是别的站点的分类 id，必须清掉
                        filtersByCategory = emptyMap()
                        scope.launch { container.selectSite(site) }
                    }
                },
                onDismiss = { showSitePicker = false },
            )
        }

        if (showFilterSheet && selectedCategory != null && filterGroups.isNotEmpty()) {
            FilterSheet(
                categoryName = selectedCategory.name,
                groups = filterGroups,
                initial = currentFilters,
                onApply = { applied ->
                    showFilterSheet = false
                    val categoryId = selectedCategoryId
                    if (categoryId != null) {
                        filtersByCategory = filtersByCategory + (categoryId to applied)
                    }
                },
                onDismiss = { showFilterSheet = false },
            )
        }
    }

    // 触底自动翻页：监听网格最后可见项，距离末尾 4 项时预取下一页
    val lastVisibleIndex by remember {
        derivedStateOf { gridState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0 }
    }
    val totalCount by remember { derivedStateOf { gridState.layoutInfo.totalItemsCount } }
    LaunchedEffect(lastVisibleIndex, totalCount, hasMore, loadingMore, itemsLoading) {
        if (hasMore && !loadingMore && !itemsLoading && totalCount > 0 &&
            lastVisibleIndex >= totalCount - 4
        ) {
            loadMore()
        }
    }
}


@Composable
private fun HomeTopBar(
    siteName: String?,
    siteCount: Int,
    filterAvailable: Boolean,
    activeFilterCount: Int,
    onFilter: () -> Unit,
    onSwitchSite: () -> Unit,
    onSettings: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(Sizes.topBar + 8.dp)
            .padding(horizontal = Space.screenH),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.Bottom) {
                Text(
                    text = "猫爪",
                    style = MaterialTheme.typography.headlineSmall,
                    color = CatClaw.colors.textPrimary,
                )
                Text(
                    text = "影视",
                    style = MaterialTheme.typography.headlineSmall,
                    color = CatClaw.colors.brand,
                )
            }
            Text(
                text = if (siteCount > 0) "$siteCount 个站点可用" else "尚未添加片源",
                style = MaterialTheme.typography.labelSmall,
                color = CatClaw.colors.textTertiary,
                maxLines = 1,
            )
        }
        CatClawChip(
            text = siteName ?: "选择片源",
            selected = true,
            onClick = onSwitchSite,
            leadingIcon = Icons.Default.SwapHoriz,
            modifier = Modifier.widthIn(max = 148.dp),
        )
        if (filterAvailable) {
            Box(contentAlignment = Alignment.TopEnd) {
                IconButton(onClick = onFilter) {
                    Icon(
                        Icons.Default.FilterList,
                        contentDescription = "筛选",
                        tint = if (activeFilterCount > 0) {
                            CatClaw.colors.brand
                        } else {
                            CatClaw.colors.textSecondary
                        },
                    )
                }
                if (activeFilterCount > 0) {
                    Box(
                        modifier = Modifier
                            .padding(top = 6.dp, end = 6.dp)
                            .size(15.dp)
                            .clip(CircleShape)
                            .background(CatClaw.colors.brand),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = "$activeFilterCount",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.onBrand,
                        )
                    }
                }
            }
        }
        IconButton(onClick = onSettings) {
            Icon(
                Icons.Default.Settings,
                contentDescription = "源配置",
                tint = CatClaw.colors.textSecondary,
            )
        }
    }
}
