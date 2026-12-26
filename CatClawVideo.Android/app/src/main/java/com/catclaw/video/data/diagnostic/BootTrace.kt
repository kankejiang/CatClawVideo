package com.catclaw.video.data.diagnostic

import android.app.ActivityManager
import android.content.Context
import android.os.Build
import java.io.File
import java.io.FileOutputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 始终开启的轻量启动轨迹。
 *
 * <p>诊断开关默认关闭，而 Android 9 / 32 位电视上的闪退经常是 native 崩溃或 LMK
 * （Java 层没有异常栈）。这里不依赖诊断开关，每个关键阶段都立刻 append + fsync 到
 * 应用私有目录，下一次启动仍能知道进程最后走到哪里。</p>
 */
object BootTrace {

    private val lock = Any()
    private val stamp = SimpleDateFormat("yyyy-MM-dd HH:mm:ss.SSS", Locale.US)
    private var file: File? = null

    fun install(context: Context) {
        synchronized(lock) {
            val target = File(context.filesDir, "diagnostic/boot.log")
            // 上一次会话最后落在哪个阶段：进程被 native 崩溃 / LMK 杀掉时 Java 侧没有栈，
            // 只剩 boot.log 里最后一行。赶在写入新的 BOOT 之前把它摘出来，回填成
            // [boot.prev_exit]，这样「上次死在哪」在重启后仍然可读（不需要 adb）。
            val previousTail = runCatching {
                if (!target.isFile) return@runCatching null
                target.readLines().lastOrNull { it.isNotBlank() }
            }.getOrNull()
            file = target
            target.parentFile?.mkdirs()
            rotateIfNeeded(target)
            writeLine(target, "BOOT", buildDeviceLine(context))
            if (previousTail != null) {
                // 行格式：`2026-12-26 17:59:03.498	[stage] detail`
                val stage = previousTail.substringAfter('\t', previousTail).trim().take(180)
                writeLine(target, "boot.prev_exit", stage)
            }
        }
    }

    /** 立即落盘；detail 不要放 Cookie、密码等敏感原文。 */
    fun mark(stage: String, detail: String = "") {
        synchronized(lock) {
            val target = file ?: return
            val suffix = if (detail.isBlank()) "" else " " + detail
            writeLine(target, stage, suffix.trimStart())
        }
    }

    fun path(context: Context): File = File(context.filesDir, "diagnostic/boot.log")

    fun tail(context: Context, maxLines: Int = 400): String = runCatching {
        val lines = path(context).readLines()
        lines.takeLast(maxLines).joinToString("\n")
    }.getOrDefault("")

    private fun buildDeviceLine(context: Context): String = buildString {
        append(Build.MANUFACTURER).append(' ').append(Build.MODEL)
        append(" · Android ").append(Build.VERSION.RELEASE)
        append(" (API ").append(Build.VERSION.SDK_INT).append(')')
        append(" · ABI=").append(Build.SUPPORTED_ABIS.joinToString(","))
        append(" · 64bit=").append(Build.SUPPORTED_64_BIT_ABIS.isNotEmpty())
        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        if (am != null) {
            val info = ActivityManager.MemoryInfo()
            runCatching { am.getMemoryInfo(info) }.onSuccess {
                append(" · total=").append(info.totalMem / 1024 / 1024).append("MB")
                append(" avail=").append(info.availMem / 1024 / 1024).append("MB")
                append(" low=").append(info.lowMemory)
            }
        }
        append(" · javaMax=").append(Runtime.getRuntime().maxMemory() / 1024 / 1024).append("MB")
    }

    private fun writeLine(target: File, stage: String, detail: String) {
        val line = "${stamp.format(Date())}\t[$stage] $detail"
        runCatching {
            FileOutputStream(target, true).use { out ->
                out.write((line + "\n").toByteArray(Charsets.UTF_8))
                out.flush()
                out.fd.sync()
            }
        }
    }

    private fun rotateIfNeeded(target: File) {
        runCatching {
            if (!target.isFile || target.length() < 512 * 1024) return
            val lines = target.readLines()
            target.writeText(lines.takeLast(800).joinToString("\n") + "\n")
        }
    }
}
