package com.catclaw.video.ui

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.content.pm.ActivityInfo
import com.catclaw.video.data.device.DeviceProfile

/** 从任意 Context 顺 wrapper 链找到宿主 Activity（Compose 里拿不到 Activity 时用）。 */
fun Context.findHostActivity(): Activity? {
    var c: Context = this
    while (c is ContextWrapper) {
        if (c is Activity) return c
        c = c.baseContext
    }
    return null
}

/**
 * 全屏播放该用哪个屏幕方向（对齐 TVBox 的「设备形态 → 转屏」语义）。
 *
 * <ul>
 *   <li>电视 / 盒子：**恒横屏**（物理上不可能竖起来，任何分辨率都横屏铺满）</li>
 *   <li>手机 + 横屏视频（电影 / 电视剧）：横屏</li>
 *   <li>手机 + 竖屏视频（9:16 短剧）：保持竖屏</li>
 * </ul>
 *
 * @param portraitVideo 视频是否竖屏；`null` = 还没拿到画面尺寸，返回 null 表示先不要动
 */
fun fullscreenOrientation(context: Context, portraitVideo: Boolean?): Int? = when {
    DeviceProfile.isTv(context) -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
    portraitVideo == null -> null
    portraitVideo -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
    else -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
}
