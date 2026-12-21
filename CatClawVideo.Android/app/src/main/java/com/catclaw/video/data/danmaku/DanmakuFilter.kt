package com.catclaw.video.data.danmaku

/**
 * 弹幕屏蔽词（本机过滤；点播 / 直播弹幕共用）。
 *
 * <p>规则：每行一条，忽略首尾空白与空行；</p>
 * <ul>
 *   <li>`/正则/` 写法按正则匹配（忽略大小写，支持 Kotlin 正则语法）；</li>
 *   <li>其余按不区分大小写的「包含」匹配。</li>
 * </ul>
 * <p>非法正则整条忽略（不让一条写错的规则把整份屏蔽词搞失效）。</p>
 */
object DanmakuFilter {

    private sealed interface Rule {
        fun matches(text: String): Boolean

        data class Keyword(val word: String) : Rule {
            override fun matches(text: String) = text.contains(word, ignoreCase = true)
        }

        data class Pattern(val regex: Regex) : Rule {
            override fun matches(text: String) = regex.containsMatchIn(text)
        }
    }

    /** 规范成「去空白、去空行、去重」的规则列表（写盘前也用它）。 */
    fun normalize(words: List<String>): List<String> =
        words.map { it.trim() }.filter { it.isNotEmpty() }.distinct()

    private fun compile(words: List<String>): List<Rule> =
        normalize(words).mapNotNull { raw ->
            if (raw.length > 2 && raw.startsWith("/") && raw.endsWith("/")) {
                val pattern = raw.substring(1, raw.length - 1)
                runCatching { Regex(pattern, RegexOption.IGNORE_CASE) }
                    .getOrNull()
                    ?.let { Rule.Pattern(it) }
            } else {
                Rule.Keyword(raw)
            }
        }

    /** 这一条文本是否命中任一屏蔽规则。 */
    fun isBlocked(text: String, rules: List<String>): Boolean {
        if (text.isBlank()) return false
        return compile(rules).any { it.matches(text) }
    }

    /** 批量过滤，保持原有时间顺序；规则为空时原样返回。 */
    fun filter(cues: List<DanmakuSource.Cue>, rules: List<String>): List<DanmakuSource.Cue> {
        val compiled = compile(rules)
        if (compiled.isEmpty() || cues.isEmpty()) return cues
        return cues.filter { cue -> compiled.none { it.matches(cue.text) } }
    }
}