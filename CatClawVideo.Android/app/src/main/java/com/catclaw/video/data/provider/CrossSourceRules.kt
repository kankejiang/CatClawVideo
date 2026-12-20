package com.catclaw.video.data.provider

import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import java.text.Normalizer
import java.util.Locale

/** 一次跨源找回的候选：分数越高越可信；只有 strict 规范化后同名才算 exact。 */
data class CrossSourceCandidate(
    val item: VodItem,
    val score: Int,
    val exact: Boolean,
)

/** 切到候选源后应定位到的线路/集；positionMs 来自旧进度。 */
data class CrossSourcePlayback(
    val routeName: String,
    val episodeName: String,
    val positionMs: Long,
)

/**
 * 跨源找回的纯逻辑：标题规范化/queries、候选粗排、剧集匹配。
 * 不访问网络/数据库，便于单测，并让 Android 与 Windows 用同一套规则。
 */
object CrossSourceRules {
    private val seasonSuffix = Regex(
        """[\s._·-]*(?:第\s*[0-9零一二三四五六七八九十百两]+\s*季|season\s*\d+|s\d{1,2})\s*$""",
        RegexOption.IGNORE_CASE,
    )
    private val countSuffix = Regex(
        """[\s._·-]*(?:全集|全\s*\d+\s*集|更新至?\s*\d+\s*集|tv\s*版)\s*$""",
        RegexOption.IGNORE_CASE,
    )
    private val bracketContent = Regex("""[\[【(（][^\]】)）]*[\]】)）]""")
    private val tokenSplit = Regex("""[\s·:：/\\|\-_,，。!?！？【】\[\]()（）]+""")

    /**
     * 搜索关键词变体：完整标题 → 去括号标签 → 去季/集数后缀 → 标题分词。
     * 与原版 SearchHelper.splitWords 的意图一致，但避免拿单字做全局搜索。
     */
    fun titleQueries(rawTitle: String, limit: Int = 4): List<String> {
        val raw = rawTitle.trim().let(::nfkc)
        if (raw.isEmpty()) return emptyList()
        val out = LinkedHashSet<String>()
        out.add(raw)
        val cleaned = cleanDisplay(raw)
        if (cleaned.isNotEmpty()) out.add(cleaned)
        val noCount = stripCountSuffix(cleaned).trim()
        if (noCount.isNotEmpty()) out.add(noCount)
        val base = stripSeason(noCount).trim()
        if (base.isNotEmpty()) out.add(base)
        if (out.size < limit && base.isNotEmpty()) {
            for (token in tokenSplit.split(base)) {
                val t = token.trim()
                if (t.length >= 2 && t.any { it.isLetterOrDigit() }) out.add(t)
                if (out.size >= limit) break
            }
        }
        return out.toList().take(limit.coerceAtLeast(1))
    }

    /** 去掉括号标签、全半角与多余空白后的展示/比较用标题。 */
    fun cleanDisplay(rawTitle: String): String {
        var text = nfkc(rawTitle).replace(bracketContent, " ")
        text = text.replace(Regex("""\s+"""), " ").trim()
        return text.trim(' ', '-', '_', '.', '·', '|', '/', '\\', ':')
    }

    fun stripSeason(rawTitle: String): String =
        seasonSuffix.replace(nfkc(rawTitle).trim(), "").trim()

    fun stripCountSuffix(rawTitle: String): String =
        countSuffix.replace(nfkc(rawTitle).trim(), "").trim()

    /** 严比较键：全半角、大小写、空白与所有标点符号都折叠掉。 */
    fun normalizedTitle(rawTitle: String): String = keepLettersAndDigits(cleanDisplay(rawTitle))

    /** 宽松比较键：再剥掉「第N季 / Season N / 全N集」这类噪声。 */
    fun baseTitle(rawTitle: String): String =
        keepLettersAndDigits(stripSeason(stripCountSuffix(stripSeason(cleanDisplay(rawTitle)))))

    /**
     * 只有严格同名（去标点/空白/括号标签后一致）才返回 true；
     * 自动跨源兜底只使用这些候选，避免把不同年份/季数的同名系列直接切走。
     */
    fun isExactTitle(sourceTitle: String, candidateTitle: String): Boolean {
        val a = normalizedTitle(sourceTitle)
        val b = normalizedTitle(candidateTitle)
        return a.isNotEmpty() && a == b
    }

    /**
     * 候选打分；明显不相关的返回 null。年份不一致只降权、不直接丢弃——
     * 老片重制、跨站年份字段缺失都很常见，让用户能在「相似结果」里看到并选择。
     */
    fun candidate(
        sourceTitle: String,
        sourceYear: String?,
        candidate: VodItem,
        sourceCategory: String? = null,
    ): CrossSourceCandidate? {
        val sourceKey = normalizedTitle(sourceTitle)
        val candKey = normalizedTitle(candidate.title)
        if (sourceKey.isEmpty() || candKey.isEmpty()) return null
        val exact = isExactTitle(sourceTitle, candidate.title)
        val sourceBase = baseTitle(sourceTitle)
        val candBase = baseTitle(candidate.title)
        var score = when {
            exact -> 100
            sourceBase.isNotEmpty() && sourceBase == candBase -> 76
            sourceBase.length >= 2 &&
                candBase.length >= 2 &&
                (sourceBase.contains(candBase) || candBase.contains(sourceBase)) -> 58
            else -> {
                val sourceTokens = tokens(sourceTitle)
                val candTokens = tokens(candidate.title)
                val shared = sourceTokens.intersect(candTokens).size
                val total = maxOf(1, sourceTokens.size)
                if (shared == 0 || (shared == 1 && total > 2)) return null
                36 + (shared * 20 / total)
            }
        }
        val sy = normalizeYear(sourceYear)
        val cy = normalizeYear(candidate.year)
        if (sy.isNotEmpty() && cy.isNotEmpty()) {
            if (sy == cy) score += 14 else score -= if (exact) 10 else 22
        }
        // 如果一边明确写了季数、另一边没写：不能算同名，但保留为相似候选。
        if (!exact && seasonNumber(sourceTitle) >= 0 && seasonNumber(candidate.title) < 0) {
            score -= 10
        }
        if (sourceCategory != null && candidate.category != null) {
            val sc = categoryKind(sourceCategory)
            val cc = categoryKind(candidate.category)
            if (sc != 0 && cc != 0) score += if (sc == cc) 8 else -12
        }
        if (score < 30) return null
        return CrossSourceCandidate(candidate, score.coerceAtLeast(0), exact)
    }

    fun rank(sourceTitle: String, sourceYear: String?, items: List<VodItem>, sourceCategory: String? = null):
        List<CrossSourceCandidate> = items.mapNotNull {
            candidate(sourceTitle, sourceYear, it, sourceCategory)
        }.distinctBy { "${it.item.sourceKey}#${it.item.id}" }
        .sortedWith(
            compareByDescending<CrossSourceCandidate> { it.exact }
                .thenByDescending { it.score }
                .thenBy { it.item.siteName ?: it.item.sourceKey }
                .thenBy { it.item.title }
        )

    /**
     * 在新源线路里找旧观看集：优先同线路名；找不到再跨线路按规范化集名/集数找；
     * 都没有时退回首选线路第一集。旧进度只随同集保留。
     */
    fun pickPlayback(
        sources: List<VodPlaySource>,
        routeName: String?,
        episodeName: String?,
        positionMs: Long,
    ): CrossSourcePlayback? {
        if (sources.isEmpty()) return null
        val wantedRoute = normalizedTitle(routeName.orEmpty())
        val wantedEp = normalizedTitle(episodeName.orEmpty())
        val order = sources.indices.sortedByDescending { idx ->
            if (wantedRoute.isNotEmpty() && normalizedTitle(sources[idx].name) == wantedRoute) 1 else 0
        }
        if (wantedEp.isNotEmpty()) {
            var best: Pair<Int, Int>? = null
            var bestScore = 0
            for (ri in order) {
                val route = sources[ri]
                for (ei in route.episodes.indices) {
                    val score = episodeMatch(wantedEp, route.episodes[ei].name)
                    if (score > bestScore) {
                        bestScore = score
                        best = ri to ei
                    }
                }
            }
            if (best != null) {
                val route = sources[best.first]
                return CrossSourcePlayback(
                    route.name,
                    route.episodes[best.second].name,
                    positionMs.coerceAtLeast(0L),
                )
            }
        }
        val route = sources.getOrNull(order.firstOrNull() ?: 0) ?: return null
        val episode = route.episodes.firstOrNull() ?: return null
        return CrossSourcePlayback(route.name, episode.name, if (wantedEp.isEmpty()) 0L else positionMs.coerceAtLeast(0L))
    }

    internal fun episodeMatch(wantedNorm: String, candidateName: String): Int {
        val cand = normalizedTitle(candidateName)
        if (wantedNorm.isEmpty() || cand.isEmpty()) return 0
        if (wantedNorm == cand) return 100
        if (wantedNorm.length >= 2 && cand.length >= 2 &&
            (wantedNorm.contains(cand) || cand.contains(wantedNorm))
        ) return 75
        val a = episodeNumber(wantedNorm)
        val b = episodeNumber(cand)
        if (a >= 0 && b >= 0 && a == b) return 65
        return 0
    }

    private fun episodeNumber(norm: String): Int {
        Regex("""第?(\d+)""").find(norm)?.groupValues?.getOrNull(1)?.toIntOrNull()?.let { return it }
        // 中文数字常见于「第十二集」：只处理 1-99 的简单写法。
        val m = Regex("""第([零一二三四五六七八九十两]+)集""").find(norm) ?: return -1
        val digits = mapOf(
            '零' to 0, '一' to 1, '二' to 2, '两' to 2, '三' to 3, '四' to 4,
            '五' to 5, '六' to 6, '七' to 7, '八' to 8, '九' to 9,
        )
        val s = m.groupValues[1]
        var total = 0
        var current = 0
        for (ch in s) {
            when (ch) {
                '十' -> { total += (if (current == 0) 1 else current) * 10; current = 0 }
                else -> current = digits[ch] ?: return -1
            }
        }
        return total + current
    }

    private fun seasonNumber(raw: String): Int {
        val text = nfkc(raw)
        val m = Regex("""(?:第\s*([0-9零一二三四五六七八九十两]+)\s*季|season\s*(\d+)|s(\d{1,2}))""", RegexOption.IGNORE_CASE)
            .find(text) ?: return -1
        val value = m.groupValues.drop(1).firstOrNull { it.isNotEmpty() } ?: return -1
        return value.toIntOrNull() ?: chineseNumber(value)
    }

    private fun chineseNumber(s: String): Int {
        val digits = mapOf('零' to 0, '一' to 1, '二' to 2, '两' to 2, '三' to 3, '四' to 4, '五' to 5, '六' to 6, '七' to 7, '八' to 8, '九' to 9)
        var total = 0
        var current = 0
        for (ch in s) {
            if (ch == '十') { total += (if (current == 0) 1 else current) * 10; current = 0 }
            else current = digits[ch] ?: return -1
        }
        return total + current
    }

    private fun tokens(raw: String): Set<String> = tokenSplit.split(cleanDisplay(raw))
        .map { normalizedTitle(stripSeason(it)) }
        .filter { it.length >= 2 }
        .toSet()

    private fun normalizeYear(raw: String?): String =
        raw.orEmpty().let { Regex("""(19|20)\d{2}""").find(it)?.value ?: "" }

    private fun categoryKind(raw: String): Int {
        val s = raw.trim()
        return when {
            s.contains("电影") || s.contains("片") && !s.contains("单片") -> 1
            s.contains("剧") || s.contains("综艺") || s.contains("动漫") || s.contains("短剧") -> 2
            else -> 0
        }
    }

    private fun keepLettersAndDigits(text: String): String = buildString(text.length) {
        for (ch in text.lowercase(Locale.ROOT)) if (ch.isLetterOrDigit()) append(ch)
    }

    private fun nfkc(text: String): String =
        runCatching { Normalizer.normalize(text, Normalizer.Form.NFKC) }.getOrDefault(text)
}
