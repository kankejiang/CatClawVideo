package com.catclaw.video.ui.theme

import androidx.compose.ui.graphics.luminance
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ThemeModeTest {

    @Test
    fun systemModeFollowsSystemDarkFlag() {
        assertTrue(ThemeState.resolveDark(ThemeMode.SYSTEM, systemDark = true))
        assertFalse(ThemeState.resolveDark(ThemeMode.SYSTEM, systemDark = false))
    }

    @Test
    fun explicitModesOverrideSystem() {
        assertFalse(ThemeState.resolveDark(ThemeMode.LIGHT, systemDark = true))
        assertTrue(ThemeState.resolveDark(ThemeMode.DARK, systemDark = false))
    }

    @Test
    fun unknownSavedModeFallsBackToSystem() {
        assertEquals(ThemeMode.SYSTEM, ThemeMode.fromKey(null))
        assertEquals(ThemeMode.SYSTEM, ThemeMode.fromKey("weird"))
        assertEquals(ThemeMode.LIGHT, ThemeMode.fromKey("light"))
        assertEquals(ThemeMode.DARK, ThemeMode.fromKey("dark"))
    }

    @Test
    fun lightColorsApplyAccentAndKeepReadableOnBrand() {
        val preset = AccentPresets.first()
        val light = LightCatClawColors.withAccent(preset)
        assertFalse(light.isDark)
        assertEquals(preset.brand, light.brand)
        assertEquals(preset.secondary, light.brandSecondary)
        assertEquals(preset.brand, light.favorite)
        assertEquals(preset.secondary, light.rating)
        // 亮色预设上选对比度更高的深墨字，而不是白色
        assertTrue(light.onBrand.luminance() < 0.2f)
        // 软底混入浅色面板后应明显比品牌色浅
        assertTrue(light.brandSoft.luminance() > light.brand.luminance())
    }

    @Test
    fun darkColorsApplyAccentPresets() {
        val preset = AccentPresets[2]
        val dark = DarkCatClawColors.withAccent(preset)
        assertTrue(dark.isDark)
        assertEquals(preset.brand, dark.brand)
        assertEquals(preset.secondary, dark.brandSecondary)
        assertTrue(dark.onBrand.luminance() < 0.2f)
    }
}