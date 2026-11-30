package com.catclaw.video.data.diagnostic

import android.util.Log as SystemLog
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** 日志级别。`code` 是落盘与解析用的单字母，与猫爪音乐的 `[D]/[I]/[W]/[E]` 一致。 */
enum class LogLevel(val code: String) {
    Debug("D"),
    Info("I"),
    Warn("W"),
    Error("E"),
    ;

    companion object {
        fun of(code: String): LogLevel? = entries.firstOrNull { it.code == code.uppercase() }
    }
}

/** 一条已解析的日志。 */
data class LogEntry(
    val timestamp: String,
    val level: LogLevel,
    val tag: String,
    val message: String,
)

/** 谁在收日志；落盘实现见 [DiagnosticLogStore]。 */
interface DiagnosticSink {
    /** 开关由设置页控制，默认关。 */
    var enabled: Boolean
    fun write(level: LogLevel, timestamp: String, tag: String, message: String)
}

/**
 * 全局日志门面（移植自猫爪音乐 `core.diagnostic.AppLog`）。
 *
 * <p>两条约定与源码一致：logcat 永远打，文件是附加通道；没注册 sink 时只是一次空判断。</p>
 */
object AppLog {

    @Volatile
    private var sink: DiagnosticSink? = null

    /** 应用启动时注册一次（[com.catclaw.video.CatClawApp.onCreate]）。 */
    fun attach(target: DiagnosticSink?) {
        sink = target
    }

    fun d(tag: String, message: String) {
        SystemLog.d(tag, message)
        emit(LogLevel.Debug, tag, message)
    }

    fun i(tag: String, message: String) {
        SystemLog.i(tag, message)
        emit(LogLevel.Info, tag, message)
    }

    fun w(tag: String, message: String, error: Throwable? = null) {
        if (error == null) SystemLog.w(tag, message) else SystemLog.w(tag, message, error)
        emit(LogLevel.Warn, tag, withError(message, error))
    }

    fun e(tag: String, message: String, error: Throwable? = null) {
        if (error == null) SystemLog.e(tag, message) else SystemLog.e(tag, message, error)
        emit(LogLevel.Error, tag, withError(message, error))
    }

    private fun withError(message: String, error: Throwable?): String =
        if (error == null) message else "$message: ${error.javaClass.simpleName} ${error.message}"

    /**
     * 最近若干条日志的内存环形缓冲，供崩溃报告取「崩溃前轨迹」。
     *
     * <p>不受落盘开关影响：默认关盘时崩溃前那几行只有这里还留着。</p>
     */
    private val ring = ArrayDeque<String>()

    const val RING_CAPACITY = 200

    fun recentLines(limit: Int = RING_CAPACITY): List<String> = synchronized(ring) {
        if (limit >= ring.size) ring.toList() else ring.toList().takeLast(limit)
    }

    private fun emit(level: LogLevel, tag: String, message: String) {
        val stamp = runCatching { clock() }.getOrDefault("")
        val safe = runCatching { DiagnosticLogRules.redact(message) }.getOrDefault(message)
        runCatching { DiagnosticLogRules.format(stamp, level, tag, safe) }.getOrNull()?.let { line ->
            synchronized(ring) {
                ring.addLast(line)
                while (ring.size > RING_CAPACITY) ring.removeFirst()
            }
        }
        val target = sink ?: return
        if (!target.enabled) return
        runCatching { target.write(level, stamp, tag, safe) }
    }

    /** 测试里换掉它就不用依赖真实时钟。 */
    var clock: () -> String = { SimpleDateFormat("HH:mm:ss.SSS", Locale.US).format(Date()) }
}
