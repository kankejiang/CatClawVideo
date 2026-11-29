package com.catclaw.video.ui.theme

import androidx.compose.runtime.Immutable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

/**
 * 设计令牌 · 颜色（TVBox 影视仓风格）。
 *
 * <p>近黑偏靛的底 + 一层层抬升的暗面板 + 橙色高亮，整体是「影院暗色」。
 * 组件不要写死 Color(0x…)，一律走 [CatClaw.colors]；主题色可切换，
 * 切换时只替换 brand / brandSecondary / brandPressed / brandSoft 四枚令牌。</p>
 */
@Immutable
data class CatClawColors(
    val isDark: Boolean,
    /** 页面底色 */
    val background: Color,
    /** 一级面板：卡片、输入框、顶栏 */
    val surface: Color,
    /** 二级面板：弹层、悬浮控件、选中态 */
    val surfaceElevated: Color,
    /** 下沉区域：骨架块、图片占位 */
    val surfaceSunken: Color,
    /** 1dp 发丝边 */
    val hairline: Color,
    /** 强调描边 */
    val hairlineStrong: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    val textTertiary: Color,
    /** 品牌主色 */
    val brand: Color,
    /** 品牌渐变的高光端（accent-2） */
    val brandSecondary: Color,
    /** 品牌色按压态 */
    val brandPressed: Color,
    /** 品牌色之上的内容色（亮底深字） */
    val onBrand: Color,
    /** 品牌色的低饱和容器 */
    val brandSoft: Color,
    val rating: Color,
    val favorite: Color,
    val success: Color,
    val warning: Color,
    val danger: Color,
    val scrim: Color,
    val skeleton: Color,
    val skeletonHighlight: Color,
)

/** 暗色（默认也是唯一形态）。 */
val DarkCatClawColors = CatClawColors(
    isDark = true,
    background = Color(0xFF07080C),
    surface = Color(0xFF12151D),
    surfaceElevated = Color(0xFF181C26),
    surfaceSunken = Color(0xFF0B0D13),
    hairline = Color(0x14FFFFFF),
    hairlineStrong = Color(0x24FFFFFF),
    textPrimary = Color(0xFFF3F5F9),
    textSecondary = Color(0xFF98A1B3),
    textTertiary = Color(0xFF6B7487),
    brand = Color(0xFFFF6B35),
    brandSecondary = Color(0xFFFFB547),
    brandPressed = Color(0xFFE85A27),
    onBrand = Color(0xFF1A0B03),
    brandSoft = Color(0xFF2A1912),
    rating = Color(0xFFFFB547),
    favorite = Color(0xFFFF6B35),
    success = Color(0xFF38D9A9),
    warning = Color(0xFFFFB547),
    danger = Color(0xFFFF4D5E),
    scrim = Color(0xFF050609),
    skeleton = Color(0xFF181C26),
    skeletonHighlight = Color(0xFF202634),
)

/** 亮色（保留结构，应用默认强制暗色）。 */
val LightCatClawColors = CatClawColors(
    isDark = false,
    background = Color(0xFFF5F6FA),
    surface = Color(0xFFFFFFFF),
    surfaceElevated = Color(0xFFEDF0F6),
    surfaceSunken = Color(0xFFE4E8F0),
    hairline = Color(0x14000000),
    hairlineStrong = Color(0x2E000000),
    textPrimary = Color(0xFF141722),
    textSecondary = Color(0xFF5B6379),
    textTertiary = Color(0xFF8B93A8),
    brand = Color(0xFFE85A27),
    brandSecondary = Color(0xFFFF8A3D),
    brandPressed = Color(0xFFC94A1B),
    onBrand = Color(0xFFFFFFFF),
    brandSoft = Color(0xFFFFE9DF),
    rating = Color(0xFFB4770B),
    favorite = Color(0xFFE0456A),
    success = Color(0xFF12805A),
    warning = Color(0xFF9A5B00),
    danger = Color(0xFFD02B2B),
    scrim = Color(0xFF000000),
    skeleton = Color(0xFFE4E8F0),
    skeletonHighlight = Color(0xFFF2F4F9),
)

/**
 * 可选主题色（设置页）。每项自带主色与高光色，其余令牌由 [withAccent] 推导。
 */
@Immutable
data class AccentPreset(
    val name: String,
    val brand: Color,
    val secondary: Color,
)

val AccentPresets = listOf(
    AccentPreset("猫爪橙", Color(0xFFFF6B35), Color(0xFFFFB547)),
    AccentPreset("琥珀", Color(0xFFFFB547), Color(0xFFFFD98A)),
    AccentPreset("霓虹蓝", Color(0xFF4A9EFF), Color(0xFF8FCBFF)),
    AccentPreset("薄荷", Color(0xFF38D9A9), Color(0xFF8CF0CF)),
    AccentPreset("莓粉", Color(0xFFF25C9C), Color(0xFFFF9BC2)),
    AccentPreset("星紫", Color(0xFF9B7ED8), Color(0xFFC9B4F5)),
)

/** 把主题色套到一套令牌上：按压态压暗、软底按 16% 混入面板色。 */
fun CatClawColors.withAccent(preset: AccentPreset): CatClawColors = copy(
    brand = preset.brand,
    brandSecondary = preset.secondary,
    brandPressed = preset.brand.copy(
        red = preset.brand.red * 0.86f,
        green = preset.brand.green * 0.86f,
        blue = preset.brand.blue * 0.86f,
    ),
    // 深色底的软底：品牌色 16% 叠在 surface 上
    brandSoft = Color(
        red = preset.brand.red * 0.16f + surface.red * 0.84f,
        green = preset.brand.green * 0.16f + surface.green * 0.84f,
        blue = preset.brand.blue * 0.16f + surface.blue * 0.84f,
    ),
    favorite = preset.brand,
    rating = preset.secondary,
)

val LocalCatClawColors = staticCompositionLocalOf { DarkCatClawColors }

/** 设计令牌访问器：`CatClaw.colors.brand`。 */
object CatClaw {
    val colors: CatClawColors
        @Composable @ReadOnlyComposable get() = LocalCatClawColors.current
}
