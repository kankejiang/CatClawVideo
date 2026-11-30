package com.catclaw.video.data.diagnostic

import android.content.Context
import android.os.Build
import com.catclaw.video.BuildConfig
import com.catclaw.video.data.prefs.Prefs
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * 诊断日志的落盘端（移植自猫爪音乐 `DiagnosticLogStore`，去掉 Hilt 改为进程单例）。
 *
 * <p>日志写到应用专属外部目录 `Android/data/<包名>/files/diagnostic/debug.log`，
 * 系统文件管理器能看到，又不需要「读取全部文件」的权限。</p>
 */
class DiagnosticLogStore private constructor(context: Context) : DiagnosticSink {

    private val appContext = context.applicationContext

    private val log = RollingLogFile(
        File(appContext.getExternalFilesDir(null) ?: appContext.filesDir, "diagnostic/debug.log"),
    )

    /** 开关落在 [Prefs] 里，设置页与查看页读到的是同一份。 */
    override var enabled: Boolean
        get() = Prefs.diagnosticLogEnabled(appContext)
        set(value) = Prefs.setDiagnosticLogEnabled(appContext, value)

    override fun write(level: LogLevel, timestamp: String, tag: String, message: String) {
        log.append(DiagnosticLogRules.format(timestamp, level, tag, message))
    }

    suspend fun entries(): List<LogEntry> = withContext(Dispatchers.IO) {
        log.readLines().mapNotNull { DiagnosticLogRules.parse(it) }
    }

    suspend fun clear() = withContext(Dispatchers.IO) { log.clear() }

    fun path(): String = log.path()

    /**
     * 把内存环形缓冲里的历史行补写进文件。
     *
     * <p>开关默认关，启动日志与开启前的上下文只留在内存里；用户刚打开开关时
     * 页面上至少能看到这些内容，而不是一片空白（也顺带验证了文件确实可写）。</p>
     */
    suspend fun seedRecent(lines: List<String>) = withContext(Dispatchers.IO) {
        lines.forEach { if (it.isNotBlank()) log.append(it) }
    }

    /** 导出诊断包（整份日志 + 一份设备信息），给系统分享用。 */
    suspend fun exportPackage(): File = withContext(Dispatchers.IO) {
        val entries = entries()
        DiagnosticPackage(logFile = File(log.path()), cacheDir = appContext.cacheDir)
            .build(
                header = DiagnosticReport.header(
                    appVersion = BuildConfig.VERSION_NAME,
                    buildNumber = BuildConfig.VERSION_CODE.toString(),
                    deviceModel = "${Build.MANUFACTURER} ${Build.MODEL}",
                    osVersion = "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})",
                    firstInstall = firstInstall(),
                    entries = entries,
                    exportedAt = EXPORT_STAMP.format(Date()),
                ),
                crashFile = CrashReporter.get(appContext).file(),
            )
    }

    private fun firstInstall(): String {
        val at = runCatching {
            appContext.packageManager.getPackageInfo(appContext.packageName, 0).firstInstallTime
        }.getOrNull() ?: return "?"
        return EXPORT_STAMP.format(Date(at))
    }

    companion object {
        private val EXPORT_STAMP = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US)

        @Volatile
        private var instance: DiagnosticLogStore? = null

        fun get(context: Context): DiagnosticLogStore =
            instance ?: synchronized(this) {
                instance ?: DiagnosticLogStore(context.applicationContext).also { instance = it }
            }
    }
}
