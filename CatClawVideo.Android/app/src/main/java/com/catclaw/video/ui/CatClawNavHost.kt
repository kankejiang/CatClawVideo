package com.catclaw.video.ui

import android.content.res.Configuration
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavHostController
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.catclaw.video.app.AppContainer
import com.catclaw.video.app.PushEvent
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.ui.components.CatClawBottomBar
import com.catclaw.video.ui.components.CatClawSideRail
import com.catclaw.video.ui.components.CatClawSnackbarState
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.MainTab
import com.catclaw.video.ui.theme.CatClaw

/**
 * 路由表。
 *
 * <p>结构：根图（main / detail / player / sourceconfig / settings / liveplayer）
 * + 主图（home / live / search / library）。竖屏底栏、横屏左侧栏只属于主图；
 * 详情、播放、设置是全屏页，系统返回键自然回到对应标签页。</p>
 */
object Routes {
    const val MAIN = "main"
    const val HOME = "home"
    const val LIVE = "live"
    const val SEARCH = "search"
    const val LIBRARY = "library"
    const val SOURCE_CONFIG = "sourceconfig"
    const val SETTINGS = "settings"
    const val ABOUT = "about"
    const val DIAGNOSTIC_LOG = "diagnosticlog"
    const val LOCAL_FILES = "localfiles"
    const val DETAIL = "detail"
    const val PLAYER = "player"
    const val LIVE_PLAYER = "liveplayer"

    fun detail(sourceKey: String, itemId: String): String =
        "$DETAIL/${Uri.encode(sourceKey)}/${Uri.encode(itemId)}"

    fun player(episodeIndex: Int): String = "$PLAYER/$episodeIndex"
}

@Composable
fun CatClawNavHost() {
    val context = LocalContext.current
    // 容器在 NavHost 之上创建：切页不重建，订阅/站点状态与已经加载的爬虫实例都保留。
    // 用进程级单例（AppContainer.get）：Activity 重建时不会再多起一个代理服务/丢状态。
    val container = remember { AppContainer.get(context) }
    val snackbar = remember { CatClawSnackbarState() }
    val rootNav = rememberNavController()

    // 手机推送：无论当前在哪个页面都要能收到（播放页打开时服务也在跑）
    LaunchedEffect(Unit) {
        container.pushEvents.collect { event ->
            when (event) {
                is PushEvent.Play -> {
                    val title = event.title.ifBlank { "手机推送" }
                    val item = VodItem(
                        // 同一地址重复推送复用同一个条目 id：音轨记忆等按条目保存的状态才能沿用
                        id = "push-" + Integer.toHexString(event.url.hashCode()),
                        sourceKey = "push",
                        title = title,
                    )
                    val source = VodPlaySource(
                        name = "推送",
                        episodes = listOf(VodEpisode(name = "推送视频", url = event.url)),
                    )
                    container.pendingPlay = PendingPlay(
                        item = item,
                        sourceList = listOf(source),
                        source = source,
                        episodeIndex = 0,
                        directUrl = event.url,
                    )
                    // 回到主图再进播放页：确保播放页重新组合（已在播放页时也能换片）
                    rootNav.navigate(Routes.player(0)) {
                        popUpTo(Routes.MAIN)
                        launchSingleTop = true
                    }
                    container.consumePush(event.id)
                }
                is PushEvent.Search -> {
                    container.requestSearch(event.keyword)
                    rootNav.popBackStack(Routes.MAIN, inclusive = false)
                    container.consumePush(event.id)
                }
                is PushEvent.Config -> {
                    // TVBox /action?do=api：远程换订阅
                    val result = container.loadSubscription(event.url)
                    result.onSuccess {
                        snackbar.show("订阅已切换：${it.count { site -> site.playable }} 个可用站点")
                    }.onFailure {
                        snackbar.show("订阅切换失败：${it.message ?: "未知错误"}")
                    }
                    container.consumePush(event.id)
                }
                is PushEvent.DanmuApi -> {
                    // TVBox /action?do=danmuApi：远程设置弹幕接口（空 = 恢复默认）
                    com.catclaw.video.data.prefs.Prefs.setDanmakuApi(context, event.url)
                    snackbar.show(
                        if (event.url.isBlank()) "已恢复默认弹幕接口" else "弹幕接口已更新"
                    )
                    container.consumePush(event.id)
                }
                is PushEvent.LiveApi -> {
                    // 直播源要先切到直播标签，由直播页消费
                    container.requestLiveApi(event.url)
                    rootNav.popBackStack(Routes.MAIN, inclusive = false)
                    container.consumePush(event.id)
                }
                null -> Unit
            }
        }
    }

    CompositionLocalProvider(LocalSnackbar provides snackbar) {
        NavHost(
            navController = rootNav,
            startDestination = Routes.MAIN,
            modifier = Modifier.fillMaxSize(),
            // 进详情 / 播放 / 设置等：新页从右滑入、旧页向左划走；返回时反向。
            enterTransition = { NavMotion.pushEnter() },
            exitTransition = { NavMotion.pushExit() },
            popEnterTransition = { NavMotion.popEnter() },
            popExitTransition = { NavMotion.popExit() },
        ) {
            composable(Routes.MAIN) {
                MainShell(container = container, rootNav = rootNav)
            }

            composable(Routes.SOURCE_CONFIG) {
                SourceConfigScreen(container = container, onBack = { rootNav.popBackStack() })
            }

            composable(Routes.SETTINGS) {
                SettingsScreen(
                    container = container,
                    onBack = { rootNav.popBackStack() },
                    onOpenSources = { rootNav.navigate(Routes.SOURCE_CONFIG) },
                    onOpenLocalFiles = { rootNav.navigate(Routes.LOCAL_FILES) },
                    onOpenDiagnosticLog = { rootNav.navigate(Routes.DIAGNOSTIC_LOG) },
                    onOpenAbout = { rootNav.navigate(Routes.ABOUT) },
                )
            }

            composable(Routes.ABOUT) {
                AboutScreen(onBack = { rootNav.popBackStack() })
            }

            composable(Routes.DIAGNOSTIC_LOG) {
                DiagnosticLogScreen(onBack = { rootNav.popBackStack() })
            }

            composable(Routes.LOCAL_FILES) {
                LocalFilesScreen(
                    onBack = { rootNav.popBackStack() },
                    onPlay = { video ->
                        val item = VodItem(
                            id = video.id,
                            sourceKey = "local",
                            title = video.title,
                        )
                        val source = VodPlaySource(
                            name = "本地",
                            episodes = listOf(VodEpisode(name = video.title, url = video.uri)),
                        )
                        container.pendingPlay = PendingPlay(
                            item = item,
                            sourceList = listOf(source),
                            source = source,
                            episodeIndex = 0,
                            directUrl = video.uri,
                        )
                        rootNav.navigate(Routes.player(0))
                    },
                )
            }

            composable(
                route = "${Routes.DETAIL}/{sourceKey}/{itemId}",
                arguments = listOf(
                    navArgument("sourceKey") { type = NavType.StringType },
                    navArgument("itemId") { type = NavType.StringType },
                ),
            ) { entry ->
                val sourceKey = entry.arguments?.getString("sourceKey").orEmpty()
                val itemId = entry.arguments?.getString("itemId").orEmpty()
                // 详情页需要完整 VodItem：优先从内存索引回查；回查不到时用最小信息构造，
                // 详情页仍能按 id 去站点拉数据（标题暂空时用占位文案）。
                val item = remember(sourceKey, itemId) {
                    container.pendingDetail
                        ?.takeIf { it.sourceKey == sourceKey && it.id == itemId }
                        ?: container.findItem(sourceKey, itemId)
                        ?: VodItem(id = itemId, sourceKey = sourceKey, title = "影片详情")
                }
                DetailScreen(
                    container = container,
                    item = item,
                    onBack = { rootNav.popBackStack() },
                    onPlay = { playItem, source, episode, episodeIndex, startPositionMs ->
                        val list = container.cachedPlaySources("${playItem.sourceKey}#${playItem.id}")
                            ?: listOf(source)
                        container.pendingPlay = PendingPlay(
                            item = playItem,
                            sourceList = list,
                            source = source,
                            episodeIndex = episodeIndex,
                            startPositionMs = startPositionMs,
                            fromDetail = true,
                        )
                        rootNav.navigate(Routes.player(episodeIndex))
                    },
                )
            }

            composable(
                route = "${Routes.PLAYER}/{episodeIndex}",
                arguments = listOf(navArgument("episodeIndex") { type = NavType.IntType }),
            ) { entry ->
                val pending = container.pendingPlay
                if (pending == null) {
                    com.catclaw.video.ui.components.CatClawScreen(
                        topBar = {
                            com.catclaw.video.ui.components.CatClawTopBar(
                                title = "播放",
                                onBack = { rootNav.popBackStack() },
                            )
                        },
                    ) {
                        com.catclaw.video.ui.components.ErrorState(
                            title = "播放参数已失效",
                            message = "请返回详情页重新选择剧集",
                            onRetry = { rootNav.popBackStack() },
                        )
                    }
                } else {
                    val sourceIdx = pending.sourceList
                        .indexOfFirst { it.name == pending.source.name }
                        .coerceAtLeast(0)
                    PlayerScreen(
                        container = container,
                        item = pending.item,
                        sourceList = pending.sourceList,
                        initialSourceIndex = sourceIdx,
                        initialEpisodeIndex = pending.episodeIndex,
                        initialPositionMs = pending.startPositionMs,
                        directUrl = pending.directUrl,
                        allowReturnToDetail = pending.fromDetail,
                        onBack = {
                            container.pendingPlay = null
                            rootNav.popBackStack()
                        },
                        onCrossSource = {
                            container.requestCrossSourceRecovery("${pending.item.sourceKey}#${pending.item.id}")
                            container.pendingPlay = null
                            if (rootNav.previousBackStackEntry?.destination?.route?.startsWith("${Routes.DETAIL}/") == true) {
                                rootNav.popBackStack()
                            } else {
                                container.pendingDetail = pending.item
                                rootNav.navigate(Routes.detail(pending.item.sourceKey, pending.item.id)) {
                                    popUpTo(Routes.PLAYER) { inclusive = true }
                                }
                            }
                        },
                    )
                }
            }

            composable(Routes.LIVE_PLAYER) {
                val live = container.pendingLive
                if (live == null) {
                    com.catclaw.video.ui.components.CatClawScreen(
                        topBar = {
                            com.catclaw.video.ui.components.CatClawTopBar(
                                title = "直播",
                                onBack = { rootNav.popBackStack() },
                            )
                        },
                    ) {
                        com.catclaw.video.ui.components.ErrorState(
                            title = "直播地址已失效",
                            message = "请返回直播页重新选择频道",
                            onRetry = { rootNav.popBackStack() },
                        )
                    }
                } else {
                    LivePlayerScreen(
                        container = container,
                        initialTitle = live.title,
                        initialUrl = live.url,
                        channels = live.channels,
                        initialIndex = live.index,
                        onBack = {
                            container.pendingLive = null
                            rootNav.popBackStack()
                        },
                    )
                }
            }
        }
    }
}

/**
 * 主图：竖屏四个标签共用底部导航；横屏换成对齐 Windows 端的左侧灯箱导航栏。
 *
 * <p>导航条由这里生成、作为参数传给各标签页 —— 每个页面仍然自己拥有顶栏与安全区，
 * 避免出现「外层一层 Scaffold、内层一层 Scaffold」的双重内边距。</p>
 */
@Composable
private fun MainShell(
    container: AppContainer,
    rootNav: NavHostController,
) {
    val tabNav = rememberNavController()
    val context = LocalContext.current
    /** TVBox DEFAULT_LOAD_LIVE：下次启动默认进入直播；本次运行中切换设置不立即跳页。 */
    val startRoute = remember { if (Prefs.startupLive(context)) Routes.LIVE else Routes.HOME }
    val backStackEntry by tabNav.currentBackStackEntryAsState()
    val currentRoute = backStackEntry?.destination?.route ?: Routes.HOME
    val selected = when (currentRoute) {
        Routes.LIVE -> MainTab.Live
        Routes.SEARCH -> MainTab.Search
        Routes.LIBRARY -> MainTab.Library
        else -> MainTab.Home
    }
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    // 更新提醒：启动后台扫描收藏/历史；「我的」导航入口显示累计待更新集数。
    val videoUpdates by container.videoUpdates.updates.collectAsStateWithLifecycle()
    val libraryUpdateBadge = videoUpdates.values.sumOf { it.newEpisodes }
    LaunchedEffect(Unit) { container.videoUpdates.startOnAppLaunch() }

    val switchTab: (MainTab) -> Unit = { tab ->
        val route = when (tab) {
            MainTab.Home -> Routes.HOME
            MainTab.Live -> Routes.LIVE
            MainTab.Search -> Routes.SEARCH
            MainTab.Library -> Routes.LIBRARY
        }
        tabNav.navigate(route) {
            popUpTo(tabNav.graph.findStartDestination().id) { saveState = true }
            launchSingleTop = true
            restoreState = true
        }
    }

    // 手机推送 / 外部入口请求搜索时自动切到搜索标签
    // （搜索页自己消费 pendingSearch，这里只负责把标签切过去）
    LaunchedEffect(Unit) {
        container.pendingSearch.collect { req ->
            if (req != null) switchTab(MainTab.Search)
        }
    }

    // 远程推送直播源：切到直播标签（直播页自己消费 pendingLiveApi）
    LaunchedEffect(Unit) {
        container.pendingLiveApi.collect { req ->
            if (req != null) switchTab(MainTab.Live)
        }
    }

    // 打开详情前暂存完整条目：路由只带 id 时回查不到，标题会退化成「影片详情」
    val openDetail: (VodItem) -> Unit = { item ->
        container.pendingDetail = item
        rootNav.navigate(Routes.detail(item.sourceKey, item.id))
    }

    val bottomBar: (@Composable () -> Unit)? = if (landscape) {
        null
    } else {
        { CatClawBottomBar(selected = selected, onSelect = switchTab, libraryBadge = libraryUpdateBadge) }
    }

    Row(modifier = Modifier.fillMaxSize()) {
        if (landscape) {
            CatClawSideRail(
                selected = selected,
                onSelect = switchTab,
                onSettings = { rootNav.navigate(Routes.SETTINGS) },
                libraryBadge = libraryUpdateBadge,
                modifier = Modifier.fillMaxHeight(),
            )
        }
        Box(modifier = Modifier.weight(1f).fillMaxHeight()) {
            Column(modifier = Modifier.fillMaxSize()) {
                Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
                    NavHost(
                        navController = tabNav,
                        startDestination = startRoute,
                        modifier = Modifier.fillMaxSize(),
                        // 标签按底栏顺序左右横滑；底栏在 NavHost 之外固定不动。
                        enterTransition = { NavMotion.tabEnter(this) },
                        exitTransition = { NavMotion.tabExit(this) },
                        popEnterTransition = { NavMotion.tabEnter(this) },
                        popExitTransition = { NavMotion.tabExit(this) },
                    ) {
                        composable(Routes.HOME) {
                            HomeScreen(
                                container = container,
                                bottomBar = null,
                                landscape = landscape,
                                onOpenItem = openDetail,
                                onOpenSources = { rootNav.navigate(Routes.SOURCE_CONFIG) },
                                onOpenSearch = { switchTab(MainTab.Search) },
                                onOpenHistory = { switchTab(MainTab.Library) },
                            )
                        }
                        composable(Routes.LIVE) {
                            LiveScreen(
                                container = container,
                                bottomBar = null,
                                landscape = landscape,
                                onPlayLive = { channel, list, index ->
                                    container.pendingLive = PendingLive(
                                        title = channel.name,
                                        url = channel.url,
                                        channels = list,
                                        index = index,
                                    )
                                    rootNav.navigate(Routes.LIVE_PLAYER)
                                },
                            )
                        }
                        composable(Routes.SEARCH) {
                            SearchScreen(
                                container = container,
                                bottomBar = null,
                                landscape = landscape,
                                onOpenItem = openDetail,
                            )
                        }
                        composable(Routes.LIBRARY) {
                            LibraryScreen(
                                container = container,
                                bottomBar = null,
                                landscape = landscape,
                                onOpenItem = openDetail,
                                onOpenSources = { rootNav.navigate(Routes.SOURCE_CONFIG) },
                                onOpenSettings = { rootNav.navigate(Routes.SETTINGS) },
                                onOpenAbout = { rootNav.navigate(Routes.ABOUT) },
                                onGoHome = { switchTab(MainTab.Home) },
                            )
                        }
                    }
                }
                if (bottomBar != null) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(CatClaw.colors.background)
                            .navigationBarsPadding()
                            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.End)),
                    ) {
                        bottomBar()
                    }
                }
            }
        }
    }
}

/** 播放页待播参数（Compose 路由不适合传对象，用容器暂存）。 */
data class PendingPlay(
    val item: VodItem,
    /** 全部线路：自动换线要遍历它们。 */
    val sourceList: List<VodPlaySource>,
    /** 用户点的那条线路。 */
    val source: VodPlaySource,
    /** 剧集在每条线路里的索引（换线时按同名下标找对应集）。 */
    val episodeIndex: Int,
    /** 续播起点（毫秒）；0 表示从头播。 */
    val startPositionMs: Long = 0L,
    /** 手机推送的直链：非空时跳过站点解析直接起播。 */
    val directUrl: String? = null,
    /** 从详情页发起：全屏按返回时要优先把当前播放器交还详情内嵌预览。 */
    val fromDetail: Boolean = false,
)

/** 直播播放参数。 */
data class PendingLive(
    val title: String,
    val url: String,
    /** 当前频道所在的列表，用于播放页上一个/下一个切换。 */
    val channels: List<LiveChannel> = emptyList(),
    val index: Int = 0,
)
