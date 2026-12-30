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
import androidx.compose.runtime.mutableStateOf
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

/** 外观模式：跟随系统 / 浅色 / 深色（设置页可选，默认跟随系统）。 */
enum class ThemeMode(val key: String, val label: String) {
    SYSTEM("system", "跟随系统"),
    LIGHT("light", "浅色"),
    DARK("dark", "深色");

    companion object {
        fun fromKey(value: String?): ThemeMode =
            entries.firstOrNull { it.key == value } ?: SYSTEM
    }
}

/**
 * 主题色 / 外观模式状态（进程内）。
 *
 * <p>设置页改主题色或外观模式时只动这里的状态，[CatClawTheme] 读到变化后重算令牌，
 * 全站（按钮、选中态、进度条与底色）一起换，不需要每页传参。</p>
 */
object ThemeState {
    var accentIndex by mutableIntStateOf(0)
        private set

    var mode by mutableStateOf(ThemeMode.SYSTEM)
        private set

    private const val KEY = "theme.accent"
    private const val KEY_MODE = "theme.mode"

    fun init(context: Context) {
        val prefs = context.getSharedPreferences("catclaw_prefs", Context.MODE_PRIVATE)
        val saved = prefs.getInt(KEY, 0)
        accentIndex = saved.coerceIn(AccentPresets.indices)
        mode = ThemeMode.fromKey(prefs.getString(KEY_MODE, ThemeMode.SYSTEM.key))
    }

    fun set(context: Context, index: Int) {
        val safe = index.coerceIn(AccentPresets.indices)
        accentIndex = safe
        context.getSharedPreferences("catclaw_prefs", Context.MODE_PRIVATE)
            .edit().putInt(KEY, safe).apply()
    }

    fun setMode(context: Context, newMode: ThemeMode) {
        mode = newMode
        context.getSharedPreferences("catclaw_prefs", Context.MODE_PRIVATE)
            .edit().putString(KEY_MODE, newMode.key).apply()
    }

    /** 把外观模式 + 系统当前深浅解析成最终是否使用暗色。 */
    fun resolveDark(mode: ThemeMode, systemDark: Boolean): Boolean = when (mode) {
        ThemeMode.SYSTEM -> systemDark
        ThemeMode.LIGHT -> false
        ThemeMode.DARK -> true
    }
}

/**
 * 全站主题入口。
 *
 * <p>外观支持跟随系统 / 浅色 / 深色三种模式（默认跟随系统）：浅色是纸白底 + 深墨字 +
 * 同一套强调色；播放器/直播等压在影像上的界面始终走暗色，不受浅色模式影响。
 * 系统栏图标颜色在这里统一设置。</p>
 */
@Composable
fun CatClawTheme(
    darkTheme: Boolean = ThemeState.resolveDark(ThemeState.mode, isSystemInDarkTheme()),
    accentIndex: Int = ThemeState.accentIndex,
    content: @Composable () -> Unit,
) {
    val accent = AccentPresets[accentIndex.coerceIn(AccentPresets.indices)]
    val base = if (darkTheme) DarkCatClawColors else LightCatClawColors
    val colors = base.withAccent(accent)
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
