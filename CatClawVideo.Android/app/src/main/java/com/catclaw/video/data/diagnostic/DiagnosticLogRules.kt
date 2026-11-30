package com.catclaw.video.data.diagnostic

/**
 * 诊断日志的纯规则：格式、解析、脱敏、筛选（移植自猫爪音乐 `DiagnosticLogRules`）。
 *
 * <p>这几条都「错起来不报错」：格式写歪 → 查看页整页空白；脱敏漏一条 →
 * 用户把日志发给别人时把源站凭据交出去。所以保持纯函数，方便单测。</p>
 */
object DiagnosticLogRules {

    /** 与猫爪音乐同一形状：`HH:mm:ss.fff\t[{L}][{tag}] {msg}`。 */
    fun format(timestamp: String, level: LogLevel, tag: String, message: String): String =
        "$timestamp\t[${level.code}][$tag] $message"

    /**
     * 时间戳段用 `\s+` 而不是 `\t`：文件被复制进聊天工具后制表符常被折成空格，
     * 严格匹配会让整页解析不出来。
     */
    private val LINE = Regex(
        """^(\d{1,2}:\d{2}:\d{2}\.\d{1,3})\s+\[([DIWE])]\[([^]\r\n]*)]\s?([\s\S]*)$""",
    )

    /** 解不出来就回 null —— 调用方按「续行」处理，绝不因为一行脏数据丢掉整个文件。 */
    fun parse(line: String): LogEntry? {
        val m = LINE.matchEntire(line) ?: return null
        val level = LogLevel.of(m.groupValues[2]) ?: return null
        return LogEntry(
            timestamp = m.groupValues[1],
            level = level,
            tag = m.groupValues[3],
            message = m.groupValues[4],
        )
    }

    /** 落盘前必须过的四道脱敏：token/password、Authorization、URL 内嵌凭据、sk- 密钥。 */
    fun redact(message: String): String = message
        .replace(Regex("(?i)\"?(api[_-]?key|apikey|token|secret|access[_-]?token|password)\"?\\s*[=:]\\s*\"?[^\"&\\s,}]+"), "$1=***")
        .replace(Regex("(?i)(authorization|bearer)(\\s*[=:]\\s*)(?:(?:basic|bearer|digest|token)\\s+)*\\S+"), "$1$2***")
        .replace(Regex("://[^/@:\\s]+:[^/@:\\s]+@"), "://***@")
        .replace(Regex("sk-[A-Za-z0-9_-]{4,}"), "sk-***")

    /** 级别/标签/关键词三个条件同时成立才留下。 */
    fun filter(
        entries: List<LogEntry>,
        level: LogLevel? = null,
        tag: String? = null,
        query: String = "",
    ): List<LogEntry> {
        val needle = query.trim()
        return entries.filter { e ->
            (level == null || e.level == level) &&
                (tag.isNullOrBlank() || e.tag == tag) &&
                (needle.isEmpty() || e.message.contains(needle, true) || e.tag.contains(needle, true))
        }
    }

    /** 文件只留最后 maxLines 行：诊断日志是滚动窗口，不是档案。 */
    fun trim(lines: List<String>, maxLines: Int): List<String> =
        if (maxLines <= 0 || lines.size <= maxLines) lines else lines.subList(lines.size - maxLines, lines.size)

    /** 页面顶部展示用的标签候选：按出现次数从多到少，同次数按名字稳定。 */
    fun tagsOf(entries: List<LogEntry>): List<String> =
        entries.groupingBy { it.tag }.eachCount().entries
            .sortedWith(compareByDescending<Map.Entry<String, Int>> { it.value }.thenBy { it.key })
            .map { it.key }
}
