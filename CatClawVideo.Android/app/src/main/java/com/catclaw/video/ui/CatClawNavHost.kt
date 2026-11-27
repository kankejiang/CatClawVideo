package com.catclaw.video.ui

import android.net.Uri
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavHostController
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.ui.components.CatClawBottomBar
import com.catclaw.video.ui.components.CatClawSnackbarState
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.MainTab

/**
 * 路由表。
 *
 * <p>结构：一个根图（main / detail / player / sourceconfig）+ 一个嵌套的主图
 * （home / search / library）。这样底部导航只属于主图，详情与播放是全屏页，
 * 系统返回键自然回到对应标签页，并且三个标签的滚动位置由 NavHost 保存。</p>
 */
object Routes {
    const val MAIN = "main"
    const val HOME = "home"
    const val SEARCH = "search"
    const val LIBRARY = "library"
    const val SOURCE_CONFIG = "sourceconfig"
    const val DETAIL = "detail"
    const val PLAYER = "player"

    fun detail(sourceKey: String, itemId: String): String =
        "$DETAIL/${Uri.encode(sourceKey)}/${Uri.encode(itemId)}"

    fun player(episodeIndex: Int): String = "$PLAYER/$episodeIndex"
}

@Composable
fun CatClawNavHost() {
    val context = LocalContext.current
    // 容器在 NavHost 之上创建：切页不重建，订阅/站点状态与已经加载的爬虫实例都保留
    val container = remember { AppContainer(context) }
    val snackbar = remember { CatClawSnackbarState() }
    val rootNav = rememberNavController()

    CompositionLocalProvider(LocalSnackbar provides snackbar) {
        NavHost(
            navController = rootNav,
            startDestination = Routes.MAIN,
            modifier = Modifier.fillMaxSize(),
        ) {
            composable(Routes.MAIN) {
                MainShell(container = container, rootNav = rootNav)
            }

            composable(Routes.SOURCE_CONFIG) {
                SourceConfigScreen(container = container, onBack = { rootNav.popBackStack() })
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
                    container.findItem(sourceKey, itemId)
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
                        onBack = {
                            container.pendingPlay = null
                            rootNav.popBackStack()
                        },
                    )
                }
            }
        }
    }
}

/**
 * 主图：三个标签共用一个底部导航。
 *
 * <p>底栏由这里生成、作为参数传给各标签页 —— 每个页面仍然自己拥有顶栏与安全区，
 * 避免出现「外层一层 Scaffold、内层一层 Scaffold」的双重内边距。</p>
 */
@Composable
private fun MainShell(
    container: AppContainer,
    rootNav: NavHostController,
) {
    val tabNav = rememberNavController()
    val backStackEntry by tabNav.currentBackStackEntryAsState()
    val currentRoute = backStackEntry?.destination?.route ?: Routes.HOME
    val selected = when (currentRoute) {
        Routes.SEARCH -> MainTab.Search
        Routes.LIBRARY -> MainTab.Library
        else -> MainTab.Home
    }

    val switchTab: (MainTab) -> Unit = { tab ->
        val route = when (tab) {
            MainTab.Home -> Routes.HOME
            MainTab.Search -> Routes.SEARCH
            MainTab.Library -> Routes.LIBRARY
        }
        tabNav.navigate(route) {
            popUpTo(tabNav.graph.findStartDestination().id) { saveState = true }
            launchSingleTop = true
            restoreState = true
        }
    }

    val bottomBar: @Composable () -> Unit = {
        CatClawBottomBar(selected = selected, onSelect = switchTab)
    }

    NavHost(
        navController = tabNav,
        startDestination = Routes.HOME,
        modifier = Modifier.fillMaxSize(),
    ) {
        composable(Routes.HOME) {
            HomeScreen(
                container = container,
                bottomBar = bottomBar,
                onOpenItem = { item -> rootNav.navigate(Routes.detail(item.sourceKey, item.id)) },
                onOpenSettings = { rootNav.navigate(Routes.SOURCE_CONFIG) },
                onOpenHistory = { switchTab(MainTab.Library) },
            )
        }
        composable(Routes.SEARCH) {
            SearchScreen(
                container = container,
                bottomBar = bottomBar,
                onOpenItem = { item -> rootNav.navigate(Routes.detail(item.sourceKey, item.id)) },
            )
        }
        composable(Routes.LIBRARY) {
            LibraryScreen(
                container = container,
                bottomBar = bottomBar,
                onOpenItem = { item -> rootNav.navigate(Routes.detail(item.sourceKey, item.id)) },
                onGoHome = { switchTab(MainTab.Home) },
            )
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
)
