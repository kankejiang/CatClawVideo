package com.catclaw.video.ui.theme

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat

private fun darkScheme(c: CatClawColors) = darkColorScheme(
    primary = c.brand,
    onPrimary = c.onBrand,
    primaryContainer = c.brandSoft,
    onPrimaryContainer = c.textPrimary,
    secondary = c.brandSecondary,
    onSecondary = c.onBrand,
    tertiary = c.favorite,
    background = c.background,
    onBackground = c.textPrimary,
    surface = c.surface,
    onSurface = c.textPrimary,
    surfaceVariant = c.surfaceElevated,
    onSurfaceVariant = c.textSecondary,
    outline = c.textTertiary,
    outlineVariant = c.hairline,
    error = c.danger,
    onError = c.onBrand,
    scrim = c.scrim,
)

private fun lightScheme(c: CatClawColors) = lightColorScheme(
    primary = c.brand,
    onPrimary = c.onBrand,
    primaryContainer = c.brandSoft,
    onPrimaryContainer = c.textPrimary,
    secondary = c.brandSecondary,
    onSecondary = c.onBrand,
    tertiary = c.favorite,
    background = c.background,
    onBackground = c.textPrimary,
    surface = c.surface,
    onSurface = c.textPrimary,
    surfaceVariant = c.surfaceElevated,
    onSurfaceVariant = c.textSecondary,
    outline = c.textTertiary,
    outlineVariant = c.hairline,
    error = c.danger,
    onError = c.onBrand,
    scrim = c.scrim,
)

/**
 * 主题色状态（进程内）。
 *
 * <p>设置页改主题色时只动这里的一个 index，[CatClawTheme] 读到变化后重算令牌，
 * 全站（按钮、选中态、进度条）一起换色，不需要每页传参。</p>
 */
object ThemeState {
    var accentIndex by mutableIntStateOf(0)
        private set

    private const val KEY = "theme.accent"

    fun init(context: Context) {
        val saved = context.getSharedPreferences("catclaw_prefs", Context.MODE_PRIVATE)
            .getInt(KEY, 0)
        accentIndex = saved.coerceIn(AccentPresets.indices)
    }

    fun set(context: Context, index: Int) {
        val safe = index.coerceIn(AccentPresets.indices)
        accentIndex = safe
        context.getSharedPreferences("catclaw_prefs", Context.MODE_PRIVATE)
            .edit().putInt(KEY, safe).apply()
    }
}

/**
 * 全站主题入口。
 *
 * <p>影院暗色是产品的第一形态，默认强制暗色（不跟随系统），避免白天亮色下
 * 影院氛围被冲淡。系统栏图标颜色在这里统一设置。</p>
 */
@Composable
fun CatClawTheme(
    darkTheme: Boolean = true,
    accentIndex: Int = ThemeState.accentIndex,
    content: @Composable () -> Unit,
) {
    val accent = AccentPresets[accentIndex.coerceIn(AccentPresets.indices)]
    val base = if (darkTheme) DarkCatClawColors else LightCatClawColors
    val colors = if (darkTheme) base.withAccent(accent) else base
    val view = LocalView.current
    val context = LocalContext.current

    if (!view.isInEditMode) {
        SideEffect {
            val activity = context.findActivity() ?: return@SideEffect
            val controller = WindowCompat.getInsetsController(activity.window, view)
            controller.isAppearanceLightStatusBars = !darkTheme
            controller.isAppearanceLightNavigationBars = !darkTheme
        }
    }

    CompositionLocalProvider(LocalCatClawColors provides colors) {
        MaterialTheme(
            colorScheme = if (darkTheme) darkScheme(colors) else lightScheme(colors),
            typography = CatClawTypography,
            shapes = CatClawShapes,
            content = content,
        )
    }
}

private tailrec fun Context.findActivity(): Activity? = when (this) {
    is Activity -> this
    is ContextWrapper -> baseContext.findActivity()
    else -> null
}
