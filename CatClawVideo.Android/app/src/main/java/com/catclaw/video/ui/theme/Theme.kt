package com.catclaw.video.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

/** 与 MAUI 版一致的近黑背景（#0B0D20，影视类应用惯用的暗色基调）。 */
val CatClawBackground = Color(0xFF0B0D20)
val CatClawSurface = Color(0xFF151831)
val CatClawPrimary = Color(0xFF4A9EFF)

private val DarkColors = darkColorScheme(
    primary = CatClawPrimary,
    background = CatClawBackground,
    surface = CatClawSurface,
    onPrimary = Color.White,
    onBackground = Color(0xFFE6E8F0),
    onSurface = Color(0xFFE6E8F0),
)

private val LightColors = lightColorScheme(
    primary = CatClawPrimary,
)

@Composable
fun CatClawTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    content: @Composable () -> Unit,
) {
    MaterialTheme(
        colorScheme = if (darkTheme) DarkColors else LightColors,
        content = content,
    )
}
