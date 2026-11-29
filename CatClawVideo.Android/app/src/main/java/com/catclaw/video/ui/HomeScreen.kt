package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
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
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.FilterList
import androidx.compose.material.icons.filled.Movie
import androidx.compose.material.icons.filled.Pets
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.CircularProgressIndicator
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
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.douban.DoubanApi
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.CatClawChip
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.ContinueCard
import com.catclaw.video.ui.components.CoverImage
import com.catclaw.video.ui.components.EmptyState
import com.catclaw.video.ui.components.ErrorState
import com.catclaw.video.ui.components.FilterSheet
import com.catclaw.video.ui.components.FooterStatus
import com.catclaw.video.ui.components.GhostButton
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.PosterCard
import com.catclaw.video.ui.components.PosterGridSkeleton
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.SectionHeader
import com.catclaw.video.ui.components.SitePickerSheet
import com.catclaw.video.ui.components.clickableNoRipple
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Sizes
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.posterColumns
import com.catclaw.video.ui.theme.rememberWidthClass
import coil.compose.AsyncImage
import kotlinx.coroutines.launch

/** action 返回的人话：优先取 msg/message/toast/content，非 JSON 时原样截断。 */
private fun actionMessage(raw: String): String {
    val text = raw.trim()
    if (text.isEmpty() || text == "{}" || text.equals("null", ignoreCase = true)) return ""
    if (text.startsWith("{") || text.startsWith("[")) {
        val obj = runCatching { org.json.JSONObject(text) }.getOrNull()
        if (obj != null) {
            for (key in listOf("msg", "message", "toast", "content", "text")) {
                val value = obj.optString(key)
                if (value.isNotBlank()) return value.take(100)
            }
        }
        return ""
    }
    if (text.startsWith("<")) return ""
    return text.take(100)
}

/**
 * 订阅壁纸：铺满首页背景，再压一层深色渐变保证文字可读（对齐 TVBox 的 wallpaper）。
 */
@Composable
private fun HomeWallpaper(url: String) {
    val background = CatClaw.colors.background
    Box(modifier = Modifier.fillMaxSize()) {
        AsyncImage(
            model = url,
            contentDescription = null,
            contentScale = ContentScale.Crop,
            alpha = 0.32f,
            modifier = Modifier.fillMaxSize(),
        )
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(
                    Brush.verticalGradient(
                        listOf(
                            background.copy(alpha = 0.35f),
                            background.copy(alpha = 0.78f),
                            background.copy(alpha = 0.96f),
                        )
                    )
                ),
        )
    }
}

/**
 * 首页（TVBox 布局）。
 *
 * <p>竖屏：大图推荐 → 继续观看 → 片库海报墙 → 热播榜/最近更新；
 * 横屏：左侧主内容 + 右侧常驻榜单。数据全部来自真实站点，不使用假数据。</p>
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(
    container: AppContainer,
    bottomBar: (@Composable () -> Unit)?,
    landscape: Boolean,
    onOpenItem: (VodItem) -> Unit,
    onOpenSources: () -> Unit,
    onOpenSearch: () -> Unit,
    onOpenHistory: () -> Unit,
) {
    val sites by container.sites.collectAsStateWithLifecycle()
    val currentSite by container.currentSite.collectAsStateWithLifecycle()
    val categories by container.categories.collectAsStateWithLifecycle()
    val loading by container.loading.collectAsStateWithLifecycle()
    val error by container.error.collectAsStateWithLifecycle()
    val context = LocalContext.current

    var selectedCategoryId by remember { mutableStateOf<String?>(null) }
    var items by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var itemsLoading by remember { mutableStateOf(false) }
    var loadingMore by remember { mutableStateOf(false) }
    var hasMore by remember { mutableStateOf(false) }
    var page by remember { mutableIntStateOf(1) }
    var refreshing by remember { mutableStateOf(false) }
    var showSitePicker by remember { mutableStateOf(false) }
    var showFilterSheet by remember { mutableStateOf(false) }
    var filtersByCategory by remember { mutableStateOf<Map<String, Map<String, String>>>(emptyMap()) }
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    /** 首页推荐：homeVideoContent + homeContent.list。 */
    var homeFeed by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    /** 网盘/设置中心的目录栈（TVBox vod_tag=folder/cover）。 */
    var folderTrail by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var folderItems by remember { mutableStateOf<List<VodItem>>(emptyList()) }
    var folderLoading by remember { mutableStateOf(false) }
    var folderEpoch by remember { mutableIntStateOf(0) }
    /** 首页推荐模式（TVBox HOME_REC）：0 豆瓣、1 数据源、2 历史。 */
    var homeRec by remember { mutableIntStateOf(Prefs.homeRec(context)) }
    var doubanHot by remember {
        mutableStateOf<List<DoubanApi.HotVideo>>(emptyList())
    }
    var doubanLoading by remember { mutableStateOf(false) }

    val scope = rememberCoroutineScope()
    val snackbar = LocalSnackbar.current
    /** 操作入口（action 卡）正在执行，避免连点重复弹窗。 */
    var actionBusy by remember { mutableStateOf(false) }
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

    var resumeTick by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        // 设置页改了首页推荐模式，回到首页时生效
        homeRec = Prefs.homeRec(context)
        resumeTick++
    }
    LaunchedEffect(resumeTick) { loadHistory() }

    // 豆瓣热播只在对应模式下请求（DoubanApi 内部有当日缓存）
    LaunchedEffect(homeRec) {
        if (homeRec != 0 || doubanHot.isNotEmpty()) return@LaunchedEffect
        doubanLoading = true
        doubanHot = runCatching { DoubanApi.yearlyHot() }.getOrDefault(emptyList())
        doubanLoading = false
    }

    // 切站时刷新推荐并清空目录栈
    LaunchedEffect(currentSite?.key) {
        val site = currentSite ?: return@LaunchedEffect
        homeFeed = emptyList()
        folderEpoch++
        folderTrail = emptyList()
        folderItems = emptyList()
        folderLoading = false
        homeFeed = runCatching {
            val banner = container.repo.getHomeBanner(site)
            val list = container.repo.getHomeRecommend(site)
            (banner + list).distinctBy { "${it.sourceKey}#${it.id}" }.take(15)
        }.getOrDefault(emptyList())
    }

    fun loadFolder(item: VodItem) {
        val site = sites.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            snackbar.show("找不到该目录所属的站点")
            return
        }
        val epoch = ++folderEpoch
        folderLoading = true
        folderItems = emptyList()
        scope.launch {
            val got = runCatching {
                container.repo.getItems(site, VodCategory(item.id, item.title), 1, emptyMap())
            }.getOrDefault(emptyList())
            if (epoch != folderEpoch) return@launch
            folderItems = got
            folderLoading = false
            if (got.isEmpty()) snackbar.show("「${item.title}」为空或需要登录")
        }
    }

    fun openFolder(item: VodItem) {
        folderTrail = folderTrail + item
        loadFolder(item)
    }

    fun closeFolder() {
        folderEpoch++
        val trail = folderTrail.dropLast(1)
        folderTrail = trail
        val parent = trail.lastOrNull()
        if (parent == null) {
            folderItems = emptyList()
            folderLoading = false
        } else {
            loadFolder(parent)
        }
    }

    /** 豆瓣卡片点击：带片名切到搜索标签（与 TVBox 年度热门行为一致）。 */
    fun searchDouban(title: String) {
        container.requestSearch(title)
        onOpenSearch()
    }

    /**
     * 点击卡片：action 入口 → 爬虫 action()；目录卡（vod_tag=folder/cover）→ 拉子列表；
     * 其余才是影片详情。
     */
    fun openItem(item: VodItem) {        if (item.action.isNotBlank()) {
            if (actionBusy) return
            val site = sites.firstOrNull { it.key == item.sourceKey }
            if (site == null) {
                snackbar.show("找不到该入口所属的站点")
                return
            }
            actionBusy = true
            scope.launch {
                snackbar.show("正在执行「${item.title}」…")
                val result = runCatching { container.repo.runAction(site, item) }.getOrNull()
                actionBusy = false
                if (result == null) {
                    snackbar.show("「${item.title}」没有返回内容，该入口可能需要在电视端使用")
                } else {
                    val msg = actionMessage(result)
                    if (msg.isNotBlank()) snackbar.show(msg) else snackbar.show("已执行「${item.title}」")
                }
            }
            return
        }
        if (item.tag == "folder" || item.tag == "cover") {
            openFolder(item)
            return
        }
        onOpenItem(item)
    }

    CatClawScreen(
        topBar = {
            if (!landscape) {
                HomeTopBar(
                    siteName = currentSite?.name,
                    siteCount = sites.count { it.playable },
                    filterAvailable = filterGroups.isNotEmpty(),
                    activeFilterCount = currentFilters.size,
                    onFilter = { showFilterSheet = true },
                    onSwitchSite = { showSitePicker = true },
                    onSearch = onOpenSearch,
                )
            }
        },
        bottomBar = bottomBar,
        background = {
            container.wallpaper?.takeIf { it.isNotBlank() }?.let { url ->
                HomeWallpaper(url)
            }
        },
    ) {
        when {
            sites.isEmpty() && !loading -> {
                EmptyState(
                    icon = Icons.Default.Movie,
                    title = "还没有片源",
                    description = "添加 TVBox / 影视仓订阅地址，\n或直接粘贴 MacCMS 接口地址",
                    actionText = "添加订阅",
                    onAction = onOpenSources,
                )
            }
            currentSite == null && !loading && sites.isNotEmpty() -> {
                EmptyState(
                    icon = Icons.Default.Movie,
                    title = "没有可用片源",
                    description = sites.firstOrNull { it.statusNote != null }?.statusNote
                        ?: "订阅里的站点当前都不可用",
                    actionText = "查看源配置",
                    onAction = onOpenSources,
                )
            }
            else -> {
                if (folderTrail.isNotEmpty()) {
                    FolderGrid(
                        columns = columns,
                        title = folderTrail.last().title,
                        items = folderItems,
                        loading = folderLoading,
                        onBack = { closeFolder() },
                        onOpen = { openItem(it) },
                    )
                } else {
                    PullToRefreshBox(
                        isRefreshing = refreshing,
                        onRefresh = { scope.launch { refreshAll() } },
                        modifier = Modifier.fillMaxSize(),
                    ) {
                        HomeGrid(
                            modifier = Modifier.fillMaxSize(),
                            columns = columns,
                            gridState = gridState,
                            items = items,
                            itemsLoading = itemsLoading,
                            loading = loading,
                            error = error,
                            history = history,
                            recommend = homeFeed,
                            homeRec = homeRec,
                            douban = doubanHot,
                            doubanLoading = doubanLoading,
                            onPickDouban = { searchDouban(it) },
                            categories = categories,
                            selectedCategoryId = selectedCategoryId,
                            onSelectCategory = { selectedCategoryId = it },
                            onOpenItem = { openItem(it) },
                            onOpenHistory = onOpenHistory,
                            onOpenSearch = onOpenSearch,
                            onSwitchSite = { showSitePicker = true },
                            onOpenSources = onOpenSources,
                            onRetry = { scope.launch { currentSite?.let { container.selectSite(it) } } },
                            loadingMore = loadingMore,
                            hasMore = hasMore,
                        )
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
    onSearch: () -> Unit,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(Sizes.topBar + 8.dp)
            .padding(horizontal = Space.screenH),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(30.dp)
                .clip(RoundedCornerShape(9.dp))
                .background(Brush.linearGradient(listOf(colors.brandSecondary, colors.brand))),
            contentAlignment = Alignment.Center,
        ) {
            Icon(Icons.Default.Pets, contentDescription = null, tint = colors.onBrand, modifier = Modifier.size(18.dp))
        }
        Spacer(Modifier.width(Space.sm))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = "猫爪影视",
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.ExtraBold),
                color = colors.textPrimary,
                maxLines = 1,
            )
            Text(
                text = if (siteCount > 0) "$siteCount 个站点可用" else "尚未添加片源",
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
            )
        }
        CatClawChip(
            text = siteName ?: "选择片源",
            selected = false,
            onClick = onSwitchSite,
            leadingIcon = Icons.Default.SwapHoriz,
            modifier = Modifier.widthIn(max = 104.dp),
        )
        if (filterAvailable) {
            Box(contentAlignment = Alignment.TopEnd) {
                IconButton(onClick = onFilter) {
                    Icon(
                        Icons.Default.FilterList,
                        contentDescription = "筛选",
                        tint = if (activeFilterCount > 0) colors.brand else colors.textSecondary,
                    )
                }
                if (activeFilterCount > 0) {
                    Box(
                        modifier = Modifier
                            .padding(top = 6.dp, end = 6.dp)
                            .size(15.dp)
                            .clip(RoundedCornerShape(Space.sm))
                            .background(colors.brand),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = "$activeFilterCount",
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.onBrand,
                        )
                    }
                }
            }
        }
        IconButton(onClick = onSearch) {
            Icon(Icons.Default.Search, contentDescription = "搜索", tint = colors.textSecondary)
        }
    }
}

@Composable
private fun FolderGrid(
    columns: Int,
    title: String,
    items: List<VodItem>,
    loading: Boolean,
    onBack: () -> Unit,
    onOpen: (VodItem) -> Unit,
) {
    val colors = CatClaw.colors
    Column(modifier = Modifier.fillMaxSize()) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(start = Space.sm, end = Space.screenH, top = Space.sm, bottom = Space.xs),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconButton(onClick = onBack) {
                Icon(
                    Icons.AutoMirrored.Filled.ArrowBack,
                    contentDescription = "返回",
                    tint = colors.textPrimary,
                )
            }
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleMedium.copy(
                        fontWeight = FontWeight.ExtraBold,
                    ),
                    color = colors.textPrimary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    text = if (loading) "加载中…" else "共 ${items.size} 项",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                )
            }
        }
        when {
            loading -> Box(
                modifier = Modifier.fillMaxSize(),
                contentAlignment = Alignment.Center,
            ) {
                CircularProgressIndicator(color = colors.brand)
            }
            items.isEmpty() -> Box(
                modifier = Modifier.fillMaxSize(),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = "目录为空",
                    style = MaterialTheme.typography.bodySmall,
                    color = colors.textSecondary,
                )
            }
            else -> LazyVerticalGrid(
                columns = GridCells.Fixed(columns),
                modifier = Modifier.fillMaxSize(),
                contentPadding = PaddingValues(
                    start = Space.screenH,
                    end = Space.screenH,
                    top = Space.xs,
                    bottom = Space.xl,
                ),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                items(items.distinctBySourceKey(), key = { "${it.sourceKey}#${it.id}" }) { item ->
                    PosterCard(item = item, onClick = { onOpen(item) })
                }
            }
        }
    }
}

@Composable
private fun HomeGrid(
    modifier: Modifier,
    columns: Int,
    gridState: androidx.compose.foundation.lazy.grid.LazyGridState,
    items: List<VodItem>,
    itemsLoading: Boolean,
    loading: Boolean,
    error: String?,
    history: List<VideoDatabase.HistoryRow>,
    recommend: List<VodItem>,
    homeRec: Int,
    douban: List<DoubanApi.HotVideo>,
    doubanLoading: Boolean,
    onPickDouban: (String) -> Unit,
    categories: List<VodCategory>,
    selectedCategoryId: String?,
    onSelectCategory: (String) -> Unit,
    onOpenItem: (VodItem) -> Unit,
    onOpenHistory: () -> Unit,
    onOpenSearch: () -> Unit,
    onSwitchSite: () -> Unit,
    onOpenSources: () -> Unit,
    onRetry: () -> Unit,
    loadingMore: Boolean,
    hasMore: Boolean,
) {
    LazyVerticalGrid(
        columns = GridCells.Fixed(columns),
        state = gridState,
        modifier = modifier,
        contentPadding = PaddingValues(
            start = Space.screenH,
            end = Space.screenH,
            top = Space.xs,
            bottom = Space.xl,
        ),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        if (history.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "history") {
                Column(modifier = Modifier.padding(top = Space.sm)) {
                    SectionHeader(
                        title = if (homeRec == 2) "观看历史" else "继续观看",
                        kicker = if (homeRec == 2) "HISTORY" else "CONTINUE",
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
                }
            }
        }

        // 首页推荐：TVBox HOME_REC 三种模式（豆瓣热播 / 数据源推荐 / 历史）
        if (homeRec == 0) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "douban") {
                Column(modifier = Modifier.padding(top = Space.sm)) {
                    DoubanHotSection(
                        videos = douban,
                        loading = doubanLoading,
                        onPick = onPickDouban,
                    )
                }
            }
        } else if (homeRec == 1 && recommend.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "recommend") {
                Column(modifier = Modifier.padding(top = Space.sm)) {
                    SectionHeader(title = "推荐", kicker = "FOR YOU")
                    Spacer(Modifier.height(Space.sm))
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        items(recommend.distinctBySourceKey(), key = { "${it.sourceKey}#${it.id}" }) { item ->
                            PosterCard(
                                item = item,
                                onClick = { onOpenItem(item) },
                                modifier = Modifier.width(112.dp),
                            )
                        }
                    }
                }
            }
        }

        item(span = { GridItemSpan(maxLineSpan) }, key = "library-header") {
            SectionHeader(
                title = "片库",
                kicker = "LIBRARY",
                modifier = Modifier.padding(top = Space.sm),
                actionText = "搜索",
                onAction = onOpenSearch,
            )
        }

        if (categories.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "categories") {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                    contentPadding = PaddingValues(bottom = Space.xs),
                ) {
                    items(categories, key = { it.id }) { category ->
                        CatClawChip(
                            text = category.name,
                            selected = category.id == selectedCategoryId,
                            onClick = { onSelectCategory(category.id) },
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
                        message = error,
                        onRetry = onRetry,
                        secondaryText = "源配置",
                        onSecondary = onOpenSources,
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
                        onAction = onSwitchSite,
                        compact = true,
                    )
                }
            }
            else -> {
                items(items.distinctBySourceKey(), key = { "${it.sourceKey}#${it.id}" }) { item ->
                    PosterCard(item = item, onClick = { onOpenItem(item) })
                }
            }
        }

        if (items.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "footer") {
                FooterStatus(loading = loadingMore, hasMore = hasMore)
            }
        }
    }
}
