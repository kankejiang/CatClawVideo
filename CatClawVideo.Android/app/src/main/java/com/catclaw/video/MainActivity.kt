package com.catclaw.video

import com.catclaw.video.data.diagnostic.BootTrace

import android.content.res.Configuration
import android.graphics.drawable.ColorDrawable
import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.CatClawNavHost
import com.catclaw.video.ui.DisplaySetupScreen
import com.catclaw.video.ui.theme.CatClawTheme
import com.catclaw.video.ui.theme.ThemeState

class MainActivity : ComponentActivity() {

    /** 当前是否横屏：横屏全局隐藏状态栏，把高度让给内容。 */
    private var landscape = false
    /** 播放页/全屏播放：状态栏与导航栏都隐藏，滑动可临时唤出。 */
    private var immersivePlayer = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        BootTrace.mark("activity.create", "landscape=${resources.configuration.orientation == Configuration.ORIENTATION_LANDSCAPE}")
        enableEdgeToEdge()
        // 播放器应用：应用窗口处于前台/可见期间常亮，不跟随系统休眠超时息屏。
        // 详情内嵌预览、首次解析缓冲、暂停查看画面都算在内；窗口不可见时该标记不生效，系统照常息屏。
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        landscape = resources.configuration.orientation == Configuration.ORIENTATION_LANDSCAPE
        // 恢复上次选择的主题色与外观模式（设置页可改）
        ThemeState.init(this)
        // 启动瞬间的窗口底色按当前外观模式铺，避免浅色模式先闪一帧深色
        window.setBackgroundDrawable(ColorDrawable(launchBackgroundColor()))
        // 命令行自检
        //   订阅链路：--es selftest <订阅地址>
        //   批量扫描：--es sub <订阅地址>
        //   spider  ：--es spider <jar地址> --es csp <类名，如 PianDan>
        //   播放验证：--es playurl <直链> [--es playref <referer>]
        intent?.getStringExtra("playurl")?.takeIf { it.isNotBlank() }?.let { url ->
            SelfTest.runPlayTest(
                url,
                intent?.getStringExtra("playref"),
                intent?.getStringExtra("playua"),
            )
        }
        intent?.getStringExtra("sub")?.takeIf { it.isNotBlank() }?.let { SelfTest.runSweep(it) }
        intent?.getStringExtra("spider")?.takeIf { it.isNotBlank() }?.let { jarUrl ->
            val csp = intent?.getStringExtra("csp")?.takeIf { it.isNotBlank() } ?: "PianDan"
            SelfTest.runSpider(jarUrl, csp, intent?.getStringExtra("ext"))
        }
        intent?.getStringExtra("selftest")?.takeIf { it.isNotBlank() }?.let { SelfTest.run(it) }
        intent?.getStringExtra("jsspider")?.takeIf { it.isNotBlank() }?.let { SelfTest.runJsSpider(it) }
        intent?.getStringExtra("subtitle")?.takeIf { it.isNotBlank() }?.let { SelfTest.runSubtitleSearch(it) }
        intent?.getStringExtra("danmaku")?.takeIf { it.isNotBlank() }?.let { name ->
            SelfTest.runDanmakuSearch(name, intent?.getStringExtra("episode").orEmpty())
        }
        setContent {
            CatClawTheme {
                // 首次启动先选「显示方式」（手机 / 电视决定全屏转屏策略），选完才能进主界面
                var displayReady by remember {
                    mutableStateOf(Prefs.displayOnboarded(this@MainActivity))
                }
                if (displayReady) {
                    CatClawNavHost()
                } else {
                    DisplaySetupScreen { displayReady = true }
                }
            }
        }
    }

    private fun launchBackgroundColor(): Int {
        val systemDark = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) ==
            Configuration.UI_MODE_NIGHT_YES
        val dark = ThemeState.resolveDark(ThemeState.mode, systemDark)
        return if (dark) 0xFF0B0D20.toInt() else 0xFFF5F6FA.toInt()
    }

    override fun onResume() {
        super.onResume()
        applySystemBars()
        // 前台 Activity 登记：加固包网盘对话框靠它判断 UI 能力
        CurrentActivityHolder.set(this)
        // Guard 系 jar 需要当前前台 Activity 才能弹对话框
        try {
            com.github.catvod.crawler.SpiderApi.setCurrentActivity(this)
        } catch (_: Throwable) {
        }
        // 加固包还会反射 AppManager.currentActivity() 弹网盘配置/扫码浮层
        try {
            com.github.tvbox.osc.util.AppManager.getInstance().addActivity(this)
        } catch (_: Throwable) {
        }
    }

    override fun onPause() {
        // 不在这里 clear：切后台时 jar 仍可能需要 Activity（如继续播放后的配置回调）。
        // 真正的弱引用由 GC 兜底；只在销毁时清理。
        super.onPause()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        landscape = newConfig.orientation == Configuration.ORIENTATION_LANDSCAPE
        applySystemBars()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        // 弹窗/输入法结束后系统栏可能被系统还原，重新按当前策略收起
        if (hasFocus) applySystemBars()
    }

    /**
     * 播放页/全屏播放进入与退出。
     *
     * <p>比横屏策略更强：状态栏和导航栏都隐藏；退出播放页后回到横屏只隐藏状态栏。</p>
     */
    fun setImmersivePlayer(immersive: Boolean) {
        if (immersivePlayer == immersive) return
        immersivePlayer = immersive
        applySystemBars()
    }

    private fun applySystemBars() {
        val controller = WindowCompat.getInsetsController(window, window.decorView)
        controller.systemBarsBehavior =
            WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        val hideStatus = landscape || immersivePlayer
        if (hideStatus) {
            controller.hide(WindowInsetsCompat.Type.statusBars())
        } else {
            controller.show(WindowInsetsCompat.Type.statusBars())
        }
        if (immersivePlayer) {
            controller.hide(WindowInsetsCompat.Type.navigationBars())
        } else {
            controller.show(WindowInsetsCompat.Type.navigationBars())
        }
    }

    override fun onDestroy() {
        CurrentActivityHolder.set(null)
        try {
            com.github.tvbox.osc.util.AppManager.getInstance().finishActivity(this)
        } catch (_: Throwable) {
        }
        super.onDestroy()
    }

    override fun onPictureInPictureModeChanged(
        isInPictureInPictureMode: Boolean,
        newConfig: Configuration,
    ) {
        super.onPictureInPictureModeChanged(isInPictureInPictureMode, newConfig)
        inPip = isInPictureInPictureMode
    }

    /**
     * 电视遥控器 CH+ / CH- 切台。
     *
     * <p>这些键经常被 PlayerView 的控制器吃掉，所以放在 Activity 层统一拦；
     * 只有直播页注册了回调时才消费，其它页面保持系统默认行为。</p>
     */
    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if (event.action == KeyEvent.ACTION_DOWN) {
            // 直播页优先：数字键换台、方向键切台/切源、确定键呼出频道列表、E/INFO 节目单、M/MENU 设置
            if (TvKeyRouter.onLiveKey?.invoke(event.keyCode) == true) {
                return true
            }
            val delta = when (event.keyCode) {
                KeyEvent.KEYCODE_CHANNEL_UP, KeyEvent.KEYCODE_PAGE_UP -> 1
                KeyEvent.KEYCODE_CHANNEL_DOWN, KeyEvent.KEYCODE_PAGE_DOWN -> -1
                else -> 0
            }
            if (delta != 0 && TvKeyRouter.onChannelSwitch?.invoke(delta) == true) {
                return true
            }
        }
        return super.dispatchKeyEvent(event)
    }

    companion object {
        /** 画中画状态：播放页据此隐藏自绘控制层（Compose 状态，切换即重组）。 */
        var inPip by mutableStateOf(false)
            private set
    }
}

/** 直播页与 Activity 之间的遥控器切台通道。 */
object TvKeyRouter {
    /** 返回 true 表示已消费该按键。 */
    @Volatile
    var onChannelSwitch: ((Int) -> Boolean)? = null

    /**
     * 直播页的原始按键通道（数字键 / 方向键 / 确定键）。
     * 返回 true 表示已消费；频道 / 节目单 / 设置面板或错误浮层打开时返回 false，
     * 把方向键与确定键交还给 Compose 焦点系统（用于面板内导航与错误态按钮）。
     */
    @Volatile
    var onLiveKey: ((Int) -> Boolean)? = null
}
