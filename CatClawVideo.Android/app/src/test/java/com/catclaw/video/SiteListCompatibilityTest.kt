package com.catclaw.video

import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.subscription.TvBoxConfigParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * clun.top/box.json 这类「分享站导出配置」的回归：
 * 重复条目、重复 key、分组占位行以及相对脚本/jar/JSON 地址都必须能安全导入。
 */
class SiteListCompatibilityTest {
    private fun sites(json: String) =
        (TvBoxConfigParser.parse(json, "clun.top", "https://clun.top/") as TvBoxConfigParser.LoadResult.Sites).sites

    @Test
    fun `exact duplicate site entries are imported once`() {
        val json = """
            {"sites":[
              {"key":"百度","name":"百度 | 采集","type":1,"api":"https://api.apibdzy.com/api.php/provide/vod/"},
              {"key":"百度","name":"百度 | 采集","type":1,"api":"https://api.apibdzy.com/api.php/provide/vod/"},
              {"key":"百度","name":"百度 | 采集","type":1,"api":"https://api.apibdzy.com/api.php/provide/vod/"}
            ]}
        """.trimIndent()
        val parsed = sites(json)
        assertEquals(1, parsed.size)
        assertEquals("百度", parsed[0].key)
        assertTrue(parsed[0].playable)
    }

    @Test
    fun `different sites sharing a key keep both with deterministic unique keys`() {
        val json = """
            {"sites":[
              {"key":"x","name":"X1","type":1,"api":"https://a.example/api.php/provide/vod/"},
              {"key":"x","name":"X1","type":1,"api":"https://a.example/api.php/provide/vod/"},
              {"key":"x","name":"X2","type":1,"api":"https://b.example/api.php/provide/vod/"},
              {"key":"x#2","name":"X3","type":1,"api":"https://c.example/api.php/provide/vod/"}
            ]}
        """.trimIndent()
        val parsed = sites(json)
        assertEquals(listOf("x", "x#2", "x#2#2"), parsed.map { it.key })
        assertEquals(listOf("X1", "X2", "X3"), parsed.map { it.name })
        assertEquals(3, parsed.map { it.key }.toSet().size)
        // 再解析一次（重新导入）仍是同一组 key，历史记录不会漂移。
        assertEquals(parsed.map { it.key }, sites(json).map { it.key })
    }

    @Test
    fun `clun style export resolves relative runtime paths and ignores group dividers`() {
        val json = """
            {"spider":"./pg.jar","sites":[
              {"key":"py_douban","name":"豆瓣[py]","type":3,"api":"./py/douban.py","ext":{}},
              {"key":"荐片","name":"荐片[js]","type":3,"api":"./js/荐片.js"},
              {"key":"飞快影视","name":"飞快影视","type":3,"api":"csp_XBPQ","ext":"./js/s/飞快.json"},
              {"key":"百度","name":"百度 | 采集","type":1,"api":"https://api.apibdzy.com/api.php/provide/vod/"},
              {"key":"百度","name":"百度 | 采集","type":1,"api":"https://api.apibdzy.com/api.php/provide/vod/"},
              {"key":"1","name":"--- 1 ---"}
            ]}
        """.trimIndent()
        val parsed = sites(json)

        // 精确重复的百度只留一条；只有 key/name 的「--- 1 ---」分组标题不算站点。
        assertEquals(4, parsed.size)
        assertEquals(4, parsed.map { it.key }.toSet().size)
        assertTrue(parsed.none { it.name.startsWith("---") })
        assertTrue(parsed.all { it.playable })

        val py = parsed.first { it.key == "py_douban" }
        assertTrue(py.playable)
        assertEquals(SpiderKind.PYTHON, py.spiderKind)
        assertEquals("https://clun.top/py/douban.py", py.api)
        assertEquals("https://clun.top/pg.jar", py.jar)
        assertEquals("{}", py.ext)

        val js = parsed.first { it.key == "荐片" }
        assertTrue(js.playable)
        assertEquals(SpiderKind.SCRIPT, js.spiderKind)
        assertTrue(js.api.startsWith("https://clun.top/js/"))
        assertTrue(js.api.endsWith(".js"))

        val xbpq = parsed.first { it.key == "飞快影视" }
        assertTrue(xbpq.playable)
        val xbpqExt = requireNotNull(xbpq.ext)
        assertTrue(xbpqExt.startsWith("https://clun.top/js/s/"))
        assertTrue(xbpqExt.endsWith(".json"))
        assertEquals("https://clun.top/pg.jar", xbpq.jar)
    }
}
