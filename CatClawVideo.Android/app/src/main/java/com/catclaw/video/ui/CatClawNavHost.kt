package com.catclaw.video.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import android.net.Uri
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource

/** 路由常量（与 MAUI 版 Shell 路由对齐，便于对照）。 */
object Routes {
    const val HOME = "home"
    const val SEARCH = "search"
    const val SOURCE_CONFIG = "sourceconfig"
    const val LIBRARY = "library"
    const val DETAIL = "detail"
    const val PLAYER = "player"
}

@Composable
fun CatClawNavHost() {
    val context = LocalContext.current
    val container = remember { AppContainer(context) }
    val navController = rememberNavController()

    NavHost(navController = navController, startDestination = Routes.HOME) {

        composable(Routes.HOME) {
            HomeScreen(
                container = container,
                onOpenSettings = { navController.navigate(Routes.SOURCE_CONFIG) },
                onOpenSearch = { navController.navigate(Routes.SEARCH) },
                onOpenLibrary = { navController.navigate(Routes.LIBRARY) },
                onOpenItem = { item -> navController.navigate("${Routes.DETAIL}/${Uri.encode(item.sourceKey)}/${Uri.encode(item.id)}") },
            )
        }

        composable(Routes.LIBRARY) {
            LibraryScreen(
                container = container,
                onBack = { navController.popBackStack() },
                onOpenItem = { item ->
                    navController.navigate("${Routes.DETAIL}/${Uri.encode(item.sourceKey)}/${Uri.encode(item.id)}")
                },
            )
        }

        composable(Routes.SEARCH) {
            SearchScreen(
                container = container,
                onBack = { navController.popBackStack() },
                onOpenItem = { item -> navController.navigate("${Routes.DETAIL}/${item.sourceKey}/${item.id}") },
            )
        }

        composable(Routes.SOURCE_CONFIG) {
            SourceConfigScreen(
                container = container,
                onBack = { navController.popBackStack() },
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
            // 详情页需要完整 VodItem：从当前已加载列表里回查；
            // 回查不到时用最小信息构造（标题暂空，详情页会以 URL 重新拉）
            val item = remember(sourceKey, itemId) {
                container.findItem(sourceKey, itemId)
                    ?: VodItem(id = itemId, sourceKey = sourceKey, title = "详情")
            }
            DetailScreen(
                container = container,
                item = item,
                onBack = { navController.popBackStack() },
                onPlay = { it, src, ep, epIdx ->
                    // 播放页需要「整个线路列表 + 当前索引」才能自动换线；用容器暂存
                    container.pendingPlay = PendingPlay(it, container.cachedPlaySources("${it.sourceKey}#${it.id}") ?: listOf(src), src, epIdx)
                    navController.navigate("${Routes.PLAYER}/$epIdx")
                },
            )
        }

        composable(
            route = "${Routes.PLAYER}/{episodeIndex}",
            arguments = listOf(navArgument("episodeIndex") { type = NavType.IntType }),
        ) { entry ->
            val pending = container.pendingPlay
            if (pending == null) {
                CenterMessage("播放参数已失效，请返回重新选择剧集")
            } else {
                val sourceIdx = pending.sourceList.indexOfFirst { it.name == pending.source.name }
                    .coerceAtLeast(0)
                PlayerScreen(
                    container = container,
                    item = pending.item,
                    sourceList = pending.sourceList,
                    initialSourceIndex = sourceIdx,
                    initialEpisodeIndex = pending.episodeIndex,
                    onBack = {
                        container.pendingPlay = null
                        navController.popBackStack()
                    },
                )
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
)
