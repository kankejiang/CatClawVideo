package com.catclaw.video

import android.app.Application
import android.content.Context
import com.catclaw.video.data.diagnostic.AppLog
import com.catclaw.video.data.diagnostic.BootTrace
import com.catclaw.video.data.diagnostic.CrashReporter
import com.catclaw.video.data.diagnostic.DiagnosticLogStore

/**
 * 应用入口。
 *
 * <p>同时承担 TVBox 兼容层的宿主注入：Guard 系爬虫 jar 会反射
 * `com.github.tvbox.osc.base.App.getInstance()` 取 Application 单例，
 * 再拿 `getCurrentActivity()` 弹网盘配置对话框。这里把真实 Application 交过去。</p>
 */
class CatClawApp : Application(), coil.ImageLoaderFactory {

    override fun onCreate() {
        super.onCreate()
        // `:node` 进程只负责跑 libnode：不初始化 QuickJS / 诊断 / Coil / TVBox 宿主，
        // 也不写主进程的 boot.log 与 crash.log（否则会覆盖主进程的崩溃现场）。
        if (isNodeProcess()) return
        BootTrace.install(this)
        BootTrace.mark("app.create.begin")
        instance = this
        try {
            com.github.tvbox.osc.base.App.attachHost(this)
        } catch (_: Throwable) {
            // 兼容层缺失不阻塞启动（仅影响 Guard 系网盘的配置对话框）
        }
        // 前台 Activity 访问器：加固包的网盘对话框需要 Activity token
        currentActivityProvider = { CurrentActivityHolder.get() }
        // QuickJS 原生库：JS 脚本爬虫创建上下文前必须加载（对齐 TVBox App）
        try {
            com.whl.quickjs.android.QuickJSLoader.init()
            BootTrace.mark("quickjs.init.ok")
        } catch (t: Throwable) {
            BootTrace.mark("quickjs.init.error", "${t.javaClass.simpleName}: ${t.message}")
            android.util.Log.w("CatClawApp", "QuickJS 初始化失败：${t.message}")
        }
        // 诊断日志：设置页开关默认关；关闭时仍打 logcat 并保留内存环形缓冲
        AppLog.attach(DiagnosticLogStore.get(this))
        CrashReporter.get(this).install()
        BootTrace.mark("app.create.ready", "diag=${DiagnosticLogStore.get(this).enabled}")
        AppLog.i(
            "App",
            "启动 v${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE}) · " +
                "${android.os.Build.MANUFACTURER} ${android.os.Build.MODEL} · " +
                "Android ${android.os.Build.VERSION.RELEASE}",
        )
    }

    /**
     * Coil 全局配置。
     *
     * <p>debug 包打开 [coil.util.DebugLogger]：封面加载失败时能直接从
     * `adb logcat -s coil` 看到 URL、HTTP 码与异常，而不是只能看到一块占位图。</p>
     */
    override fun newImageLoader(): coil.ImageLoader =
        coil.ImageLoader.Builder(this)
            .apply {
                if (BuildConfig.DEBUG) logger(coil.util.DebugLogger())
            }
            .build()

    /** 由 MainActivity 在 onResume/onPause 维护。 */
    var currentActivityProvider: (() -> android.app.Activity?)? = null
        private set

    /** 本进程是不是猫源宿主进程（`<包名>:node`）。 */
    private fun isNodeProcess(): Boolean =
        processName().endsWith(":node")

    companion object {
        lateinit var instance: CatClawApp
            private set

        fun context(): Context = instance

        private fun processName(): String = runCatching {
            if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.P) {
                return@runCatching Application.getProcessName()
            }
            java.io.File("/proc/self/cmdline").readText().trim('\u0000', ' ', '\n')
        }.getOrDefault("")
    }
}
