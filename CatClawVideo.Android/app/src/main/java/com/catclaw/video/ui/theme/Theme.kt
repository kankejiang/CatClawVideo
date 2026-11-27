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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat

private fun darkScheme(c: CatClawColors) = darkColorScheme(
    primary = c.brand,
    onPrimary = c.onBrand,
    primaryContainer = c.brandSoft,
    onPrimaryContainer = c.textPrimary,
    secondary = c.rating,
    onSecondary = c.background,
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
    secondary = c.rating,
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
 * 全站主题入口。
 *
 * <p>默认跟随系统深浅色；应用整体是「影院暗色」优先，若产品需要强制暗色，
 * 在 `MainActivity.setContent` 里传 `darkTheme = true` 即可。</p>
 *
 * <p>系统栏图标颜色在这里统一设置：暗色用浅色图标，亮色用深色图标，
 * 避免亮色主题下状态栏文字看不见（这是 edge-to-edge 下最常见的低级问题）。</p>
 */
@Composable
fun CatClawTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    content: @Composable () -> Unit,
) {
    val colors = if (darkTheme) DarkCatClawColors else LightCatClawColors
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
