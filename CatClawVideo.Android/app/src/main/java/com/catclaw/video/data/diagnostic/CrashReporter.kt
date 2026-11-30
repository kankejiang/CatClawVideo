package com.catclaw.video.data.diagnostic

import android.content.Context
import android.util.Log
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 未捕获异常落盘（移植自猫爪音乐 `CrashReporter`）：写 `files/crash.log`。
 *
 * <p>不挂调试器直接跑时闪退是没有任何信息的；写成文件之后 `adb pull` 就能拿到。
 * 写完转交给上一个处理器，避免吞掉系统那份崩溃日志。</p>
 */
class CrashReporter private constructor(context: Context) {

    private val appContext = context.applicationContext

    /** 崩溃文件路径（`files/crash.log`）。 */
    fun path(): String = file().absolutePath

    /** 最近一次崩溃的完整文本（没有则为空串）。 */
    fun readText(): String =
        runCatching { if (file().isFile) file().readText() else "" }.getOrDefault("")

    fun clear() {
        runCatching { file().delete() }
    }

    /** 由 Application 在一次启动里调一次。 */
    fun install() {
        val previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { thread, error ->
            runCatching { write(thread, error) }
            previous?.uncaughtException(thread, error)
        }
    }

    private fun write(thread: Thread, error: Throwable) {
        val text = CrashReportRules.format(
            timestamp = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date()),
            throwableText = "thread=${thread.name}\n" + Log.getStackTraceString(error),
            recentLines = AppLog.recentLines(),
        )
        file().writeText(text)
    }

    /** 崩溃日志文件；也供诊断包打包使用。 */
    fun file(): File = File(appContext.filesDir, "crash.log")

    companion object {
        @Volatile
        private var instance: CrashReporter? = null

        fun get(context: Context): CrashReporter =
            instance ?: synchronized(this) {
                instance ?: CrashReporter(context.applicationContext).also { instance = it }
            }
    }
}
