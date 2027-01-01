package com.catclaw.video.ui

import androidx.compose.animation.AnimatedContentTransitionScope
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.ui.unit.IntOffset
import androidx.navigation.NavBackStackEntry
import com.catclaw.video.ui.theme.Motion

/**
 * 页面切换动效 · 左右横滑。
 *
 * <p>进入下一页（push）：新页从右侧整屏滑入，旧页同步向左划走；
 * 返回（pop，含系统返回手势）：新页从左侧滑入，旧页向右划走。
 * 两页位移互补，过渡过程中始终铺满可视区，不会露出窗口底色。</p>
 *
 * <p>时长复用 [Motion.base]（220ms）与标准减速曲线；只做位移，不触发重新布局，
 * 且 Compose 动画会自动跟随系统「移除动画 / 动画时长缩放」设置。</p>
 */
internal object NavMotion {

    private val slideSpec = tween<IntOffset>(
        durationMillis = Motion.base,
        easing = FastOutSlowInEasing,
    )

    // ── 根导航（主界面 ↔ 详情 ↔ 播放 / 设置及其子页）────────────────

    /** push：新页自右侧整屏滑入。 */
    fun pushEnter(): EnterTransition =
        slideInHorizontally(slideSpec) { fullWidth -> fullWidth }

    /** push：旧页向左整屏划走。 */
    fun pushExit(): ExitTransition =
        slideOutHorizontally(slideSpec) { fullWidth -> -fullWidth }

    /** pop：上一页自左侧整屏滑回。 */
    fun popEnter(): EnterTransition =
        slideInHorizontally(slideSpec) { fullWidth -> -fullWidth }

    /** pop：当前页向右整屏划走。 */
    fun popExit(): ExitTransition =
        slideOutHorizontally(slideSpec) { fullWidth -> fullWidth }

    // ── 主图标签（首页 / 直播 / 搜索 / 我的）────────────────────────
    // 底栏固定在 MainShell 外层，不随页面滑动；方向按底栏从左到右的顺序判定。

    private val tabOrder = listOf(Routes.HOME, Routes.LIVE, Routes.SEARCH, Routes.LIBRARY)

    private fun tabIndex(route: String?): Int = tabOrder.indexOf(route).coerceAtLeast(0)

    private fun movingRight(scope: AnimatedContentTransitionScope<NavBackStackEntry>): Boolean =
        tabIndex(scope.targetState.destination.route) >= tabIndex(scope.initialState.destination.route)

    /** 标签切换入场：往右切从右侧进，往左切从左侧进。 */
    fun tabEnter(scope: AnimatedContentTransitionScope<NavBackStackEntry>): EnterTransition {
        val right = movingRight(scope)
        return slideInHorizontally(slideSpec) { fullWidth -> if (right) fullWidth else -fullWidth }
    }

    /** 标签切换退场：往右切向左划走，往左切向右划走。 */
    fun tabExit(scope: AnimatedContentTransitionScope<NavBackStackEntry>): ExitTransition {
        val right = movingRight(scope)
        return slideOutHorizontally(slideSpec) { fullWidth -> if (right) -fullWidth else fullWidth }
    }
}
