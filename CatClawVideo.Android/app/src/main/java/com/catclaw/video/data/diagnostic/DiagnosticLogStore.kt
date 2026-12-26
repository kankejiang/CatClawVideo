package com.catclaw.video.data.diagnostic

import android.content.Context
import android.content.ContentValues
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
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
        set(value) {
            Prefs.setDiagnosticLogEnabled(appContext, value)
            BootTrace.mark("diagnostic.enabled", value.toString())
        }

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
        DiagnosticPackage(
            logFile = File(log.path()),
            cacheDir = appContext.cacheDir,
            bootFile = BootTrace.path(appContext),
            // 猫源（Node）运行时的日志与启动错误：原生崩溃时 Java 侧无栈，靠它们定位
            extraFiles = buildList {
                val runtimeDir = File(appContext.filesDir, "node-runtime")
                // bootstrap 以 dataRoot（work/）为工作目录，日志落在 work/ 下
                add(File(runtimeDir, "work/supervisor.log"))
                add(File(runtimeDir, "runtime-status.json.err"))
            },
        )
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

    /**
     * 直接保存诊断包到公共下载目录，不再经过系统分享/文件选择器：
     * Android 10+ 走 MediaStore（无需存储权限），旧系统写 Download/CatClawVideo。
     */
    suspend fun savePackageToDownloads(): Result<String> = withContext(Dispatchers.IO) {
        runCatching {
            val zip = exportPackage()
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val resolver = appContext.contentResolver
                val values = ContentValues().apply {
                    put(MediaStore.MediaColumns.DISPLAY_NAME, zip.name)
                    put(MediaStore.MediaColumns.MIME_TYPE, "application/zip")
                    put(
                        MediaStore.MediaColumns.RELATIVE_PATH,
                        Environment.DIRECTORY_DOWNLOADS + "/CatClawVideo",
                    )
                    put(MediaStore.MediaColumns.IS_PENDING, 1)
                }
                val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                    ?: error("系统下载目录不可写")
                try {
                    resolver.openOutputStream(uri)?.use { out ->
                        zip.inputStream().use { it.copyTo(out) }
                    } ?: error("无法写入系统下载目录")
                    resolver.update(
                        uri,
                        ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) },
                        null,
                        null,
                    )
                    "Download/CatClawVideo/${zip.name}"
                } catch (t: Throwable) {
                    resolver.delete(uri, null, null)
                    throw t
                }
            } else {
                val dir = File(
                    Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS),
                    "CatClawVideo",
                )
                if (!dir.exists() && !dir.mkdirs()) error("无法创建下载目录")
                val target = File(dir, zip.name)
                zip.copyTo(target, overwrite = true)
                target.absolutePath
            }
        }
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
