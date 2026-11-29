package com.catclaw.video.data.device

import android.app.UiModeManager
import android.content.Context
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.view.WindowManager
import com.catclaw.video.data.prefs.Prefs
import kotlin.math.min

/**
 * 设备形态识别（手机 / 电视），用于决定**全屏播放时的屏幕方向策略**。
 *
 * <p>为什么需要显式区分：手机横竖都能转，短剧（9:16）横屏播反而难受；
 * 而电视/盒子物理上不可能竖起来，任何视频都必须横屏铺满。TVBox 用
 * `getUiMode()` 做同样的事（`UI_MODE_TYPE_TELEVISION`）。</p>
 *
 * <p>自动识别顺序（先精确后兜底）：</p>
 * <ol>
 *   <li>`UiModeManager.currentModeType` = TELEVISION / APPLIANCE（系统自己声明的电视模式）</li>
 *   <li>`FEATURE_LEANBACK` / `FEATURE_TELEVISION`（Android TV 必备特性）</li>
 *   <li>无触屏 + 短边分辨率足够大（遥控设备：盒子、电视、投影仪）</li>
 * </ol>
 *
 * <p>用户可以在「设置 → 设备设置」里覆盖成 手机 / 电视；[isTv] 返回最终生效值。</p>
 */
object DeviceProfile {

    /** 跟随系统自动识别。 */
    const val MODE_AUTO = 0

    /** 强制按手机处理：全屏时按视频横竖切换方向。 */
    const val MODE_PHONE = 1

    /** 强制按电视处理：全屏恒横屏。 */
    const val MODE_TV = 2

    fun autoDetectTv(context: Context): Boolean {
        val pm = context.packageManager

        val uiMode = context.getSystemService(Context.UI_MODE_SERVICE) as? UiModeManager
        when (uiMode?.currentModeType) {
            Configuration.UI_MODE_TYPE_TELEVISION,
            Configuration.UI_MODE_TYPE_APPLIANCE,
            -> return true
        }

        if (pm.hasSystemFeature(PackageManager.FEATURE_LEANBACK)) return true
        if (pm.hasSystemFeature(PackageManager.FEATURE_TELEVISION)) return true

        // 兜底：没有触屏的设备（遥控器盒子 / 电视 / 投影）+ 分辨率辅助判断。
        // 短边 >= 500dp 基本可以排除「带触屏的小屏设备」被误判的情况。
        val hasTouch = pm.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN)
        if (hasTouch) return false
        val dm = context.resources.displayMetrics
        val shortSideDp = min(dm.widthPixels, dm.heightPixels) / dm.density
        return shortSideDp >= 500f || !hasTouch
    }

    /** 当前**生效**的形态：用户显式选择优先，否则自动识别。 */
    fun isTv(context: Context): Boolean = when (Prefs.deviceMode(context)) {
        MODE_TV -> true
        MODE_PHONE -> false
        else -> autoDetectTv(context)
    }

    fun modeLabel(mode: Int): String = when (mode) {
        MODE_PHONE -> "手机"
        MODE_TV -> "电视"
        else -> "自动"
    }

    /** 设置项右侧的显示文本：自动时带上识别结果，用户一眼知道当前按什么策略跑。 */
    fun currentLabel(context: Context): String {
        val mode = Prefs.deviceMode(context)
        return if (mode == MODE_AUTO) {
            "自动（${if (autoDetectTv(context)) "电视" else "手机"}）"
        } else {
            modeLabel(mode)
        }
    }

    /** 设置弹窗里的一行诊断信息：分辨率 + 有无触屏 + 自动识别结果。 */
    fun autoSummary(context: Context): String {
        val (w, h) = screenSize(context)
        val hasTouch = context.packageManager.hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN)
        return "${w}×${h} · " +
            (if (hasTouch) "触屏" else "无触屏") +
            " · 自动识别为${if (autoDetectTv(context)) "电视" else "手机"}"
    }

    /**
     * 真实屏幕分辨率。
     *
     * <p>`resources.displayMetrics` 给的是**窗口**尺寸（扣掉状态栏/导航栏，
     * 实测手机上会显示成 1440×3063 这种怪数字），所以优先用 [Display.getRealMetrics]。</p>
     */
    @Suppress("DEPRECATION")
    private fun screenSize(context: Context): Pair<Int, Int> {
        return try {
            val wm = context.getSystemService(Context.WINDOW_SERVICE) as WindowManager
            val metrics = android.util.DisplayMetrics()
            wm.defaultDisplay.getRealMetrics(metrics)
            metrics.widthPixels to metrics.heightPixels
        } catch (_: Throwable) {
            val dm = context.resources.displayMetrics
            dm.widthPixels to dm.heightPixels
        }
    }
}
