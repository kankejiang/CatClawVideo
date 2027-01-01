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
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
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
import com.catclaw.video.data.diagnostic.AppLog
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
import kotlinx.coroutines.delay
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

    // 列表状态委托给容器：进入详情页会销毁本页组合，remember 会全部丢失，
    // 返回后就会退回第一个分类、重新请求首屏（慢站点因此频繁「加载失败」）。
    var selectedCategoryId by container.homeCategoryIdState
    var items by container.homeItemsState
    var itemsLoading by remember { mutableStateOf(false) }
    /** 首屏已出现、剩余条目还在逐帧追加（一边加载一边填充）。 */
    var itemsFilling by remember { mutableStateOf(false) }
    var loadingMore by remember { mutableStateOf(false) }
    var hasMore by container.homeHasMoreState
    var page by container.homePageState
    var refreshing by remember { mutableStateOf(false) }
    var showSitePicker by remember { mutableStateOf(false) }
    /** 站点弹层里正在切换的目标站点；加载分类期间保持弹层并显示转圈。 */
    var switchingSiteKey by remember { mutableStateOf<String?>(null) }
    var showFilterSheet by remember { mutableStateOf(false) }
    var filtersByCategory by container.homeFiltersState
    var history by remember { mutableStateOf<List<VideoDatabase.HistoryRow>>(emptyList()) }
    /** 首页推荐：homeVideoContent + homeContent.list。 */
    var homeFeed by container.homeFeedState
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
    // 从容器恢复上次的滚动位置：详情页返回后不会跳回顶部
    val gridState = rememberLazyGridState(
        initialFirstVisibleItemIndex = container.homeScrollIndex.coerceAtLeast(0),
    )
    DisposableEffect(gridState) {
        onDispose { container.homeScrollIndex = gridState.firstVisibleItemIndex }
    }

    // 没点过分类时直接用第一个分类：不要在 LaunchedEffect 里回写 selectedCategoryId，
    // 回写会让 effect 的 key 变化 → 自身被取消重启，首屏会因此请求两次（慢站点更明显）。
    val selectedCategory = categories.firstOrNull { it.id == selectedCategoryId }
        ?: categories.firstOrNull()
    val effectiveCategoryId = selectedCategory?.id
    val currentFilters: Map<String, String> =
        effectiveCategoryId?.let { filtersByCategory[it] }.orEmpty()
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

    /** 站点 + 分类 + 筛选的指纹：命中时首页直接用已加载的列表，不再请求。 */
    fun listCacheKey(
        site: VodSite,
        category: VodCategory?,
        filter: Map<String, String>,
    ): String = "${site.key}|${category?.id.orEmpty()}|${filter.toSortedMap()}"

    suspend fun loadMore() {
        val site = currentSite ?: return
        val category = selectedCategory ?: return
        loadingMore = true
        try {
            val next = page + 1
            val got = runCatching { container.repo.getItems(site, category, next, currentFilters) }
                .getOrDefault(emptyList())
            val existing = items.mapTo(HashSet()) { "${it.sourceKey}#${it.id}" }
            val fresh = got.filter { "${it.sourceKey}#${it.id}" !in existing }
            val merged = if (fresh.isNotEmpty()) items + fresh else items
            if (fresh.isNotEmpty()) {
                items = merged
                page = next
                container.rememberItems(merged)
            }
            // 对齐 TVBox：本页没有新内容（或已到 pagecount）就停止加载
            hasMore = fresh.isNotEmpty()
            container.cacheHomeList(listCacheKey(site, category, currentFilters), merged, page, hasMore)
            AppLog.d("Home", "首页加载更多：第 $next 页 ${fresh.size} 条，hasMore=$hasMore")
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
            // 分类加载是容器级的：离开首页也不会被取消，这里只是等它跑完
            if (categories.isEmpty()) {
                container.selectSiteAsync(site)
                container.awaitSiteSelected()
            }
            val cat = container.categories.value
                .firstOrNull { it.id == selectedCategoryId }
                ?: container.categories.value.firstOrNull()
            val fresh = fetchFirstPage(site, cat, currentFilters)
            val key = listCacheKey(site, cat, currentFilters)
            val reachedEnd = fresh.isNotEmpty() && cat != null
            items = fresh
            page = 1
            hasMore = reachedEnd
            itemsFilling = false
            container.homeCacheKey = key
            container.homeSiteKey = site.key
            container.rememberItems(fresh)
            container.cacheHomeList(key, fresh, 1, reachedEnd)
            loadHistory()
        } finally {
            refreshing = false
        }
    }

    var reloadTick by remember { mutableIntStateOf(0) }
    LaunchedEffect(categories, currentSite?.key, selectedCategoryId, currentFilters, reloadTick, loading) {
        val site = currentSite ?: return@LaunchedEffect
        // 分类还在拉时先别取首屏：否则会先用「无分类」发一次 homeContent，
        // 等分类回来又发一次，冷启动对同一爬虫并打两次（玩偶类站点会偶发空/超时）。
        if (loading && categories.isEmpty()) return@LaunchedEffect
        val cat = selectedCategory

        val key = listCacheKey(site, cat, currentFilters)
        // ① 缓存命中：从详情页或其它底部标签回来时沿用原分类/列表/分页，
        // 不再打一次站点接口；玩偶这类慢站点正是靠这里避免反复「加载失败」。
        if (container.homeCacheKey == key && items.isNotEmpty()) {
            container.homeSiteKey = site.key
            return@LaunchedEffect
        }
        // ② 切回之前看过的分类：命中内存缓存直接秒开，不发请求。
        container.cachedHomeList(key)?.let { snapshot ->
            itemsFilling = false
            itemsLoading = false
            container.homeScrollIndex = 0
            runCatching { gridState.scrollToItem(0) }
            items = snapshot.items
            page = snapshot.page
            hasMore = snapshot.hasMore
            container.homeCacheKey = key
            container.homeSiteKey = site.key
            container.rememberItems(snapshot.items)
            AppLog.d("Home", "首页 ${site.name} 分类=${cat?.name ?: "推荐"} 命中缓存 ${snapshot.items.size} 条")
            return@LaunchedEffect
        }

        itemsLoading = true
        itemsFilling = false
        items = emptyList()
        hasMore = false
        page = 1
        container.homeScrollIndex = 0
        runCatching { gridState.scrollToItem(0) }
        var fullPage: List<VodItem>? = null
        var fillFinished = false
        try {
            val fresh = fetchFirstPage(site, cat, currentFilters)
            val unique = fresh.distinctBySourceKey()
            fullPage = unique
            container.rememberItems(unique)
            // 先把首屏几行铺出来（骨架 → 真卡片），其余条目按帧追加：
            // 数据一边到一边填充，不用等整页卡片全部布局完才亮屏。
            val firstCount = minOf(unique.size, maxOf(columns * 2, 6))
            items = unique.take(firstCount)
            itemsLoading = false
            val reachedEnd = unique.isNotEmpty() && cat != null
            if (unique.isNotEmpty()) {
                container.homeCacheKey = key
                container.homeSiteKey = site.key
                container.cacheHomeList(key, unique, 1, reachedEnd)
            }
            if (firstCount < unique.size) {
                itemsFilling = true
                val chunk = maxOf(columns * 3, 9)
                for (batch in unique.drop(firstCount).chunked(chunk)) {
                    delay(16)
                    items = items + batch
                }
                itemsFilling = false
            }
            hasMore = reachedEnd
            fillFinished = true
            AppLog.d("Home", "首页 ${site.name} 分类=${cat?.name ?: "推荐"} 首屏 ${unique.size} 条")
        } finally {
            // 中途点进详情 / 切分类导致协程取消：把完整一页落回状态，回来时不至只剩半页。
            if (!fillFinished) {
                fullPage?.let { full ->
                    items = full
                    hasMore = full.isNotEmpty() && cat != null
                }
            }
            itemsFilling = false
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

    // 切站时刷新推荐并清空目录栈。
    // 推荐位只在「数据源推荐」模式（homeRec == 1）才展示：其它模式不必多打
    // homeVideoContent/homeContent，把爬虫让给首屏分类请求，切站更快。
    LaunchedEffect(currentSite?.key, loading, homeRec) {
        val site = currentSite ?: return@LaunchedEffect
        if (loading && categories.isEmpty()) return@LaunchedEffect
        folderEpoch++
        folderTrail = emptyList()
        folderItems = emptyList()
        folderLoading = false
        if (homeRec != 1) {
            homeFeed = emptyList()
            container.homeFeedSiteKey = null
            return@LaunchedEffect
        }
        // 从详情页返回同样会重建组合，推荐位没必要每次重拉
        if (container.homeFeedSiteKey == site.key && homeFeed.isNotEmpty()) return@LaunchedEffect
        homeFeed = emptyList()
        container.homeFeedSiteKey = site.key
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

    val loadingLabel = when {
        switchingSiteKey != null && categories.isEmpty() -> "正在切换站点…"
        selectedCategory != null -> "正在加载「${selectedCategory.name}」…"
        else -> "正在加载片库…"
    }

    CatClawScreen(
        topBar = {
            // 横屏也保留右上角入口：切站/筛选不能只存在于竖屏顶栏。
            HomeTopBar(
                siteName = currentSite?.name,
                siteCount = sites.count { it.playable },
                filterAvailable = filterGroups.isNotEmpty(),
                activeFilterCount = currentFilters.size,
                onFilter = { showFilterSheet = true },
                onSwitchSite = { showSitePicker = true },
                onSearch = onOpenSearch,
            )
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
                val safeMode = error?.takeIf { it.contains("异常退出") }
                EmptyState(
                    icon = Icons.Default.Movie,
                    title = if (safeMode != null) "已进入安全模式" else "还没有片源",
                    description = safeMode
                        ?: "添加 TVBox / 影视仓订阅地址，\n或直接粘贴 MacCMS 接口地址",
                    actionText = if (safeMode != null) "去源配置" else "添加订阅",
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
                            itemsFilling = itemsFilling,
                            loading = loading,
                            loadingLabel = loadingLabel,
                            error = error,
                            history = history,
                            recommend = homeFeed,
                            homeRec = homeRec,
                            douban = doubanHot,
                            doubanLoading = doubanLoading,
                            onPickDouban = { searchDouban(it) },
                            categories = categories,
                            selectedCategoryId = effectiveCategoryId,
                            onSelectCategory = { selectedCategoryId = it },
                            onOpenItem = { openItem(it) },
                            onOpenHistory = onOpenHistory,
                            onOpenSearch = onOpenSearch,
                            onFilter = { showFilterSheet = true },
                            onSwitchSite = { showSitePicker = true },
                            onOpenSources = onOpenSources,
                            onRetry = {
                                // 手动重试要打破「空结果也缓存」的短路，否则点一次还是旧结果
                                container.homeCacheKey = null
                                container.homeFeedSiteKey = null
                                reloadTick++
                                // 换站/拉分类交给容器作用域，进详情或切 tab 不会把它取消
                                currentSite?.let { container.selectSiteAsync(it) }
                            },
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
                switchingKey = switchingSiteKey,
                onPick = { site ->
                    if (switchingSiteKey == null) {
                        if (site.key == currentSite?.key) {
                            showSitePicker = false
                        } else {
                            switchingSiteKey = site.key
                            container.resetHomeState()
                            homeFeed = emptyList()
                            folderEpoch++
                            folderTrail = emptyList()
                            folderItems = emptyList()
                            scope.launch { gridState.scrollToItem(0) }
                            // 同样交给容器作用域：切完片源马上进详情也不会中断分类加载
                            container.selectSiteAsync(site)
                            scope.launch {
                                try {
                                    container.awaitSiteSelected()
                                    val err = container.error.value
                                    if (err == null) snackbar.show("已切换到 ${site.name}")
                                } finally {
                                    if (switchingSiteKey == site.key) switchingSiteKey = null
                                    showSitePicker = false
                                }
                            }
                        }
                    }
                },
                onManageSources = {
                    if (switchingSiteKey == null) {
                        showSitePicker = false
                        onOpenSources()
                    }
                },
                onDismiss = { if (switchingSiteKey == null) showSitePicker = false },
            )
        }

        if (showFilterSheet) {
            FilterSheet(
                categoryName = selectedCategory?.name ?: currentSite?.name ?: "当前站点",
                groups = filterGroups,
                initial = currentFilters,
                onApply = { applied ->
                    showFilterSheet = false
                    // 首屏没点过分类时用的是第一个分类，筛选条件要记在它名下
                    val categoryId = effectiveCategoryId
                    if (categoryId != null) {
                        filtersByCategory = filtersByCategory + (categoryId to applied)
                    }
                },
                onDismiss = { showFilterSheet = false },
            )
        }
    }

    // 对齐 TVBox 的触底加载：滚到最后几项就取下一页。
    // 不能把 loadingMore 放进 LaunchedEffect 的 key —— loadMore() 自己会改它，
    // 状态一变就重组、effect 被取消，正在跑的翻页请求会被打断，表现就是「只加载一页」。
    LaunchedEffect(hasMore, itemsLoading) {
        if (!hasMore) return@LaunchedEffect
        snapshotFlow {
            val info = gridState.layoutInfo
            (info.visibleItemsInfo.lastOrNull()?.index ?: -1) to info.totalItemsCount
        }.collect { (lastVisible, total) ->
            if (total > 0 && lastVisible >= total - 4 && !loadingMore && !itemsLoading) {
                loadMore()
            }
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
                text = if (siteCount > 0) {
                    (siteName?.takeIf { it.isNotBlank() }?.let { "$it · " } ?: "") + "$siteCount 个站点可用"
                } else {
                    "尚未添加片源"
                },
                style = MaterialTheme.typography.labelSmall,
                color = colors.textTertiary,
                maxLines = 1,
            )
        }
        CatClawChip(
            text = "切换站点",
            selected = false,
            onClick = onSwitchSite,
            leadingIcon = Icons.Default.SwapHoriz,
            modifier = Modifier.widthIn(max = 116.dp),
        )
        TextButton(onClick = onFilter) {
            Icon(
                Icons.Default.FilterList,
                contentDescription = null,
                tint = if (activeFilterCount > 0) colors.brand else colors.textSecondary,
                modifier = Modifier.size(18.dp),
            )
            Spacer(Modifier.width(4.dp))
            Text(
                text = if (activeFilterCount > 0) "筛选 $activeFilterCount" else "筛选",
                style = MaterialTheme.typography.labelSmall,
                color = if (activeFilterCount > 0) colors.brand else colors.textSecondary,
            )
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
    itemsFilling: Boolean,
    loading: Boolean,
    loadingLabel: String,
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
    onFilter: () -> Unit,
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
                        actionText = "历史",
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
                actionText = "筛选",
                onAction = onFilter,
            )
        }

        if (categories.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "categories") {
                LazyRow(
                    horizontalArrangement = Arrangement.spacedBy(Space.sm),
                    contentPadding = PaddingValues(bottom = Space.xs),
                ) {
                    items(categories.distinctBy { it.id }, key = { it.id }) { category ->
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
                    Column(verticalArrangement = Arrangement.spacedBy(Space.md)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(Space.sm),
                        ) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(16.dp),
                                strokeWidth = 2.dp,
                                color = CatClaw.colors.brand,
                            )
                            Text(
                                text = loadingLabel,
                                style = MaterialTheme.typography.labelMedium,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        PosterGridSkeleton(columns = columns, rows = 3)
                    }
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
                    PosterCard(
                        item = item,
                        onClick = { onOpenItem(item) },
                        // 新条目淡入、旧条目重排带过渡：一边填充数据一边有生长感
                        modifier = Modifier.animateItem(),
                    )
                }
            }
        }

        if (items.isNotEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }, key = "footer") {
                FooterStatus(loading = loadingMore || itemsFilling, hasMore = hasMore)
            }
        }
    }
}
