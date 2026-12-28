package com.catclaw.video

import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.provider.MacCmsProvider
import com.catclaw.video.data.subscription.TvBoxConfigParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 裤佬（Jsnzkpg）订阅回归。
 *
 * <p>这份配置是 `$#dhcfjno#$` AES 十六进制信封解出来的明文，站点结构很有代表性：</p>
 * <ul>
 *   <li>1 个 csp_Douban jar 站点、20 个 .py 脚本、5 个 .js 脚本；</li>
 *   <li>2 个 MacCMS 直连站点，但作者把它们标成了 `type=4`；</li>
 *   <li>另有 1 个 `type=4` 其实是体育直播/赛程接口（class 里带 @直播 / @赛程）。</li>
 * </ul>
 *
 * <p>旧解析只在 type 0/1 时认 MacCMS，导致 `t4`（标准 provide/vod 接口）被整条丢弃；
 * 现在 type 4 + provide/vod 也按 MacCMS 处理，只有真正的直播/赛程接口仍标不可用。</p>
 */
class JsnzSourceTest {

    private fun sourceText(): String =
        javaClass.getResourceAsStream("/jsnz-source.json")
            ?.bufferedReader(Charsets.UTF_8)
            ?.use { it.readText() }
            ?: error("测试资源 jsnz-source.json 缺失")

    private fun parse(): List<com.catclaw.video.data.model.VodSite> {
        val result = TvBoxConfigParser.parse(sourceText(), "gh-proxy.org", "")
        assertTrue("应解析成站点列表，实际 $result", result is TvBoxConfigParser.LoadResult.Sites)
        return (result as TvBoxConfigParser.LoadResult.Sites).sites
    }

    @Test
    fun `parses all sites and keeps only the live schedule site unplayable`() {
        val sites = parse()
        assertEquals(30, sites.size)
        assertEquals(29, sites.count { it.playable })

        val live = sites.first { it.key == "18" }
        assertFalse(live.playable)
        val note = live.statusNote
        assertNotNull(note)
        assertTrue(note.orEmpty().contains("type 4"))
        assertTrue(note.orEmpty().contains("直播"))
    }

    @Test
    fun `type4 site with provide-vod api is routed to maccms`() {
        val sites = parse()
        val t4 = sites.first { it.key == "t4" }
        assertEquals(4, t4.type)
        assertEquals(SpiderKind.NONE, t4.spiderKind)
        assertTrue(t4.playable)
        assertTrue(MacCmsProvider().canHandle(t4))
    }

    @Test
    fun `buildUrl drops probe params already present in the api`() {
        val t4 = parse().first { it.key == "t4" }
        val url = MacCmsProvider().buildUrl(t4.api, "ac=videolist&pg=1")
        assertEquals(
            "http://8.134.205.252:39466/pz/sx4k.php/api.php/provide/vod?ac=videolist&pg=1",
            url,
        )
    }

    @Test
    fun `script and jar sites keep their runtime kinds`() {
        val sites = parse()
        val jar = sites.first { it.key == "裤佬片单" }
        assertEquals(SpiderKind.JAR, jar.spiderKind)
        assertTrue(jar.playable)

        assertEquals(20, sites.count { it.spiderKind == SpiderKind.PYTHON })
        assertEquals(5, sites.count { it.spiderKind == SpiderKind.SCRIPT })
    }
}
