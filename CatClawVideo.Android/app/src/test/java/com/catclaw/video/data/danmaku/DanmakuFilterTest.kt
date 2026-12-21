package com.catclaw.video.data.danmaku

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class DanmakuFilterTest {

    private fun cue(text: String) = DanmakuSource.Cue(1f, 1, 25, 0xFFFFFF, text)

    @Test
    fun keywordMatchesIgnoringCaseAndWhitespace() {
        val rules = listOf("  剧透党 ", "", "  ", "SPOILER")
        assertTrue(DanmakuFilter.isBlocked("前面有个剧透党出没", rules))
        assertTrue(DanmakuFilter.isBlocked("big spoiler here", rules))
        assertFalse(DanmakuFilter.isBlocked("好看！", rules))
    }

    @Test
    fun slashSyntaxIsRegexAndInvalidRegexIsIgnored() {
        val rules = listOf("/^\\d+$/", "/[unclosed/")
        assertTrue(DanmakuFilter.isBlocked("12345", rules))
        assertFalse(DanmakuFilter.isBlocked("abc123", rules))
        // 非法正则整条忽略：不能让它变成「什么都能匹配」也不能抛异常
        assertFalse(DanmakuFilter.isBlocked("[unclosed", rules))
    }

    @Test
    fun filterKeepsOrderAndDropsBlockedOnly() {
        val cues = listOf(cue("第一"), cue("剧透：凶手是他"), cue("第二"), cue("666"))
        val filtered = DanmakuFilter.filter(cues, listOf("剧透", "/^\\d+$/"))
        assertEquals(listOf("第一", "第二"), filtered.map { it.text })
    }

    @Test
    fun emptyRulesReturnOriginalList() {
        val cues = listOf(cue("a"), cue("b"))
        assertEquals(cues, DanmakuFilter.filter(cues, listOf(" ", "")))
        assertEquals(cues, DanmakuFilter.filter(cues, emptyList()))
    }

    @Test
    fun normalizeTrimsDropsBlanksAndDeduplicates() {
        assertEquals(listOf("a", "b"), DanmakuFilter.normalize(listOf(" a ", "b", "", "a", "  ")))
    }
}