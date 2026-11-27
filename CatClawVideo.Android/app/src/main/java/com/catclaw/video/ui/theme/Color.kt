package com.catclaw.video.ui.theme

import androidx.compose.runtime.Immutable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

/**
 * 设计令牌 · 颜色。
 *
 * <p>整套配色是「影院暗色」为第一形态：近黑偏靛的底 + 低饱和面板 + 单一品牌蓝，
 * 只在评分/收藏两处引入暖色点缀。亮色不是简单反相，背景降到冷灰白、品牌蓝加深，
 * 保证白底上的对比度（AA）。</p>
 *
 * <p>命名规则：表面按「海拔」分三层（background &lt; surface &lt; surfaceElevated），
 * 组件不要直接写死 Color(0x…)，一律走 [CatClaw.colors]。</p>
 */
@Immutable
data class CatClawColors(
    /** 深色主题标记：少数需要按主题分支的绘制（渐变遮罩强度等）用它。 */
    val isDark: Boolean,
    /** 页面底色。 */
    val background: Color,
    /** 一级面板：卡片、输入框、顶栏。 */
    val surface: Color,
    /** 二级面板：弹层、悬浮控件、选中态。 */
    val surfaceElevated: Color,
    /** 下沉区域：骨架块、图片占位。 */
    val surfaceSunken: Color,
    /** 1dp 描边（分隔线、卡片外框）。 */
    val hairline: Color,
    /** 强调描边（选中、聚焦）。 */
    val hairlineStrong: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    val textTertiary: Color,
    /** 品牌色：主按钮、选中芯片、进度条。 */
    val brand: Color,
    /** 品牌色按压态。 */
    val brandPressed: Color,
    /** 品牌色之上的内容色（暗底深字）。 */
    val onBrand: Color,
    /** 品牌色的低饱和容器（选中芯片底、标记底）。 */
    val brandSoft: Color,
    /** 评分/榜单强调（暖金）。 */
    val rating: Color,
    /** 收藏（暖玫红）。 */
    val favorite: Color,
    val success: Color,
    val warning: Color,
    val danger: Color,
    /** 视频页遮罩（顶部/底部渐变用）。 */
    val scrim: Color,
    /** 骨架屏基色。 */
    val skeleton: Color,
    /** 骨架屏高光。 */
    val skeletonHighlight: Color,
)

/** 暗色（默认形态）。 */
val DarkCatClawColors = CatClawColors(
    isDark = true,
    background = Color(0xFF0B0D20),
    surface = Color(0xFF14172B),
    surfaceElevated = Color(0xFF1D2138),
    surfaceSunken = Color(0xFF10132A),
    hairline = Color(0x1FFFFFFF),
    hairlineStrong = Color(0x334A9EFF),
    textPrimary = Color(0xFFF1F3FA),
    textSecondary = Color(0xFFA8AFC8),
    textTertiary = Color(0xFF6C7492),
    brand = Color(0xFF4A9EFF),
    brandPressed = Color(0xFF3B84DB),
    onBrand = Color(0xFF04121F),
    brandSoft = Color(0xFF16304D),
    rating = Color(0xFFFFC46B),
    favorite = Color(0xFFFF6B8A),
    success = Color(0xFF3DDC97),
    warning = Color(0xFFFFB454),
    danger = Color(0xFFFF6B6B),
    scrim = Color(0xFF05060E),
    skeleton = Color(0xFF1A1E36),
    skeletonHighlight = Color(0xFF242A47),
)

/** 亮色（跟随系统时启用）。 */
val LightCatClawColors = CatClawColors(
    isDark = false,
    background = Color(0xFFF5F7FC),
    surface = Color(0xFFFFFFFF),
    surfaceElevated = Color(0xFFEDF1FA),
    surfaceSunken = Color(0xFFE5EAF5),
    hairline = Color(0x14000000),
    hairlineStrong = Color(0x331F7AE0),
    textPrimary = Color(0xFF14172A),
    textSecondary = Color(0xFF5B6379),
    textTertiary = Color(0xFF8B93A8),
    brand = Color(0xFF1F7AE0),
    brandPressed = Color(0xFF1863B8),
    onBrand = Color(0xFFFFFFFF),
    brandSoft = Color(0xFFDDEBFF),
    rating = Color(0xFFB4770B),
    favorite = Color(0xFFE0456A),
    success = Color(0xFF12805A),
    warning = Color(0xFF9A5B00),
    danger = Color(0xFFD02B2B),
    scrim = Color(0xFF000000),
    skeleton = Color(0xFFE5EAF5),
    skeletonHighlight = Color(0xFFF1F5FC),
)

val LocalCatClawColors = staticCompositionLocalOf { DarkCatClawColors }

/** 设计令牌访问器：`CatClaw.colors.brand`。 */
object CatClaw {
    val colors: CatClawColors
        @Composable @ReadOnlyComposable get() = LocalCatClawColors.current
}
