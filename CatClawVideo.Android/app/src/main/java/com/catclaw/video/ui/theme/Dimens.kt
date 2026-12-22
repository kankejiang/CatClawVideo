package com.catclaw.video.ui.theme

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/**
 * 设计令牌 · 间距。
 *
 * <p>只用 4 的倍数（2 只用于文字与图标的微调）。不要写 `padding(13.dp)` 这种
 * 随手值——它是 UI 看起来「不整齐」最常见的来源。</p>
 */
object Space {
    val xxs: Dp = 2.dp
    val xs: Dp = 4.dp
    val sm: Dp = 8.dp
    val md: Dp = 12.dp
    val lg: Dp = 16.dp
    val xl: Dp = 24.dp
    val xxl: Dp = 32.dp
    val huge: Dp = 48.dp

    /** 页面左右安全边距（列表、卡片统一用它）。 */
    val screenH: Dp = 16.dp
}

/** 设计令牌 · 圆角。 */
object Radius {
    val xs: Dp = 6.dp
    val sm: Dp = 10.dp
    val md: Dp = 12.dp
    val lg: Dp = 18.dp
    val xl: Dp = 24.dp

    /** 胶囊（芯片、头像、进度条）。 */
    val pill: Dp = 999.dp
}

/** 设计令牌 · 尺寸。 */
object Sizes {
    val topBar: Dp = 56.dp
    val bottomBar: Dp = 60.dp
    /** 横屏左侧导航栏宽度（对齐 Windows 端 88px 灯箱栏）。 */
    val rail: Dp = 88.dp
    val button: Dp = 40.dp
    val buttonSmall: Dp = 34.dp
    val chip: Dp = 32.dp
    val posterAspect: Float = 2f / 3f
    val backdropAspect: Float = 16f / 9f
}

/**
 * 设计令牌 · 动效。
 *
 * <p>三个时长覆盖全部交互：按压反馈要快（120ms），状态切换要稳（220ms），
 * 入场/展开要能看到过程（360ms）。曲线统一用 [androidx.compose.animation.core.FastOutSlowInEasing]
 * 之外的 Material 标准曲线；不引入弹跳，影视类应用不需要玩具感。</p>
 */
object Motion {
    const val fast: Int = 120
    const val base: Int = 220
    const val slow: Int = 360
}

/** 设计令牌 · 海拔（暗色下用「提亮」代替阴影）。 */
object Elevation {
    val card: Dp = 0.dp
    val sheet: Dp = 0.dp
    val floating: Dp = 6.dp
}

/**
 * 响应式断点（与 Material 3 window size class 对齐，但不引入额外依赖）：
 * Compact &lt; 600dp ≤ Medium &lt; 900dp ≤ Expanded。
 */
enum class WidthClass { Compact, Medium, Expanded }

@Composable
fun rememberWidthClass(): WidthClass {
    val width = LocalConfiguration.current.screenWidthDp
    return when {
        width < 600 -> WidthClass.Compact
        width < 900 -> WidthClass.Medium
        else -> WidthClass.Expanded
    }
}

/** 海报墙列数：手机 3 列、折叠屏/平板 5 列、桌面/电视 6 列。 */
val WidthClass.posterColumns: Int
    get() = when (this) {
        WidthClass.Compact -> 3
        WidthClass.Medium -> 5
        WidthClass.Expanded -> 6
    }

/** 剧集网格列数。 */
val WidthClass.episodeColumns: Int
    get() = when (this) {
        WidthClass.Compact -> 5
        WidthClass.Medium -> 6
        WidthClass.Expanded -> 8
    }

/** 表单/设置类页面的内容最大宽度（避免平板上被拉成一整行）。 */
val WidthClass.formMaxWidth: Dp
    get() = when (this) {
        WidthClass.Compact -> Dp.Unspecified
        WidthClass.Medium -> 640.dp
        WidthClass.Expanded -> 760.dp
    }

/**
 * 把内容限制在可读宽度内并水平居中。手机上是 no-op（铺满）。
 */
@Composable
fun CenteredContent(
    modifier: Modifier = Modifier,
    maxWidth: Dp = rememberWidthClass().formMaxWidth,
    content: @Composable BoxScope.() -> Unit,
) {
    if (maxWidth == Dp.Unspecified) {
        Box(modifier = modifier.fillMaxWidth(), content = content)
    } else {
        Box(modifier = modifier.fillMaxWidth(), contentAlignment = Alignment.TopCenter) {
            Box(modifier = Modifier.fillMaxWidth().widthIn(max = maxWidth), content = content)
        }
    }
}
