package com.catclaw.video.data.diagnostic

/**
 * 崩溃报告的文本格式（移植自猫爪音乐 `CrashReportRules`）。
 *
 * <p>除了时间与堆栈，还带一段崩溃前的日志轨迹（[AppLog] 的内存环形缓冲）——
 * 只给一个堆栈，用户报过来的东西仍然定位不了「他刚才在干什么」。</p>
 */
object CrashReportRules {

    const val MAX_LOG_LINES = 60

    const val LOG_SECTION_HEAD = "--- 崩溃前日志 ---"

    fun format(
        timestamp: String,
        throwableText: String,
        recentLines: List<String>,
        maxLines: Int = MAX_LOG_LINES,
    ): String = buildString {
        append('[').append(timestamp).append("] UnhandledException\n")
        append(throwableText.trimEnd()).append('\n')
        val tail = if (recentLines.size > maxLines) recentLines.takeLast(maxLines) else recentLines
        if (tail.isNotEmpty()) {
            append('\n').append(LOG_SECTION_HEAD).append('\n')
            tail.forEach { append(it.trimEnd()).append('\n') }
        }
    }
}
