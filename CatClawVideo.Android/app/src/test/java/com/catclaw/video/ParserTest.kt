package com.catclaw.video

import com.catclaw.video.data.danmaku.DanmakuSource
import com.catclaw.video.data.model.parsePeople
import com.catclaw.video.data.provider.MacCmsXml
import com.catclaw.video.data.provider.SpiderJsonParser
import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.subscription.SubscriptionRef
import com.catclaw.video.data.subscription.TvBoxConfigParser
import com.catclaw.video.ui.components.parseCoverSpec
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 纯 JVM 单元测试：覆盖解析层里「有明确对错」的逻辑。
 *
 * <p>这些用例都是从 TVBox 源码与真机实测结论反推出来的回归点 ——
 * 每个断言背后都对应一次真实的 bug 或协议约定。</p>
 */
class ParserTest {

    // ── 订阅三重解密 ────────────────────────────────────────────

    @Test
    fun `isBinary detects jpeg and png`() {
        val jpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0x00, 0x00)
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47)
        assertTrue(SubscriptionDecoder.isBinary(jpeg))
        assertTrue(SubscriptionDecoder.isBinary(png))
        assertTrue(!SubscriptionDecoder.isBinary("{\"a\":1}".toByteArray()))
    }

    @Test
    fun `json bytes marked as image content type are decoded as text`() {
        // 王二小放牛娃等源：HTTP 响应头是 image/jpeg、URL 以 .jpg 结尾，
        // 但真实字节是明文 TVBox JSON。不能按 Content-Type 误送进图片隐写通道。
        val json = """{"spider":"http://x/spider.jpg;md5;abc","sites":[{"key":"a","name":"A"}]}"""
        assertEquals(json, SubscriptionDecoder.decodeResponseText(json.toByteArray()))
        val realJpegWithoutStego = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0x00, 0x00)
        assertNull(SubscriptionDecoder.decodeResponseText(realJpegWithoutStego))
    }

    @Test
    fun `image steganography extracts base64 config after IEND`() {
        // 构造：假 PNG（含 IEND + 4 字节 CRC）+ base64 配置
        val config = """{"sites":[{"key":"a","name":"A","type":1,"api":"http://x"}]}"""
        val b64 = java.util.Base64.getEncoder().encodeToString(config.toByteArray())
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47) + "xxxxIEND".toByteArray() +
            byteArrayOf(0, 0, 0, 0) + b64.toByteArray()
        val out = SubscriptionDecoder.tryExtractFromImage(png)
        assertNotNull("应能从 IEND 之后解出配置", out)
        assertTrue(out!!.startsWith("{"))
    }

    @Test
    fun `image steganography handles salt prefix not multiple of 4`() {
        // 盐长 10（非 4 倍数）——4 字节对齐循环永远试不到真起点，
        // 必须靠 eyJ / W1si 标志定位。这是 MAUI 版 2026-09-26 实测的形态。
        val config = """{"sites":[]}"""
        val b64 = java.util.Base64.getEncoder().encodeToString(config.toByteArray())
        val salt = "Rn5dFaW95"  // 10 字符，全是 base64 合法字符
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47) + "xxxxIEND".toByteArray() +
            byteArrayOf(0, 0, 0, 0) + (salt + b64).toByteArray()
        val out = SubscriptionDecoder.tryExtractFromImage(png)
        assertNotNull("盐前缀形态也应能解出", out)
    }

    // ── 订阅配置解析 ────────────────────────────────────────────

    @Test
    fun `parse tvbox config with sites and global spider`() {
        val json = """
            {"spider":"http://x/spider.jar;md5;abc",
             "flags":["youku","qq"],
             "danmaku":"http://x/danmu?name={name}&episode={episode}",
             "sites":[
               {"key":"m1","name":"MacCMS","type":1,"api":"http://api1/"},
               {"key":"s1","name":"Spider","type":3,"api":"csp_Wogg"}
             ]}
        """.trimIndent()
        val r = TvBoxConfigParser.parse(json, "test", "http://x/")
        assertTrue(r is TvBoxConfigParser.LoadResult.Sites)
        val sites = (r as TvBoxConfigParser.LoadResult.Sites).sites
        assertEquals(2, sites.size)
        // MacCMS type=1 + http → 可播
        assertTrue(sites[0].playable)
        // spider 站点回退到全局 jar
        assertEquals("http://x/spider.jar", sites[1].jar?.substringBefore(';'))
        // flags 与 danmaku 都应被读出来
        assertEquals(listOf("youku", "qq"), r.vipFlags)
        assertEquals("http://x/danmu?name={name}&episode={episode}", r.danmakuUrl)
    }

    @Test
    fun `parse multiline repos returns lines`() {
        val json = """
            {"urls":[{"name":"线路1","url":"http://a/cfg.json"},{"name":"线路2","url":"http://b/cfg.json"}]}
        """.trimIndent()
        val r = TvBoxConfigParser.parse(json, "test", "")
        assertTrue(r is TvBoxConfigParser.LoadResult.Lines)
        assertEquals(2, (r as TvBoxConfigParser.LoadResult.Lines).lines.size)
    }

    @Test
    fun `bare maccms response auto-detected as single site`() {
        // 用户直接把 api.php 地址当订阅贴进来的情况
        val json = """{"code":1,"class":[{"type_id":1,"type_name":"电影"}]}"""
        val r = TvBoxConfigParser.parse(json, "host", "http://api.example.com/api.php/provide/vod/")
        assertTrue(r is TvBoxConfigParser.LoadResult.Sites)
        val sites = (r as TvBoxConfigParser.LoadResult.Sites).sites
        assertEquals(1, sites.size)
        assertEquals(1, sites[0].type)
        assertTrue(sites[0].playable)
    }

    @Test
    fun `relative jar path resolved against subscription base`() {
        val json = """{"sites":[{"key":"a","name":"A","type":3,"api":"csp_X","jar":"./libs/x.jar"}]}"""
        val r = TvBoxConfigParser.parse(json, "test", "http://host/dir/sub.json")
        val site = (r as TvBoxConfigParser.LoadResult.Sites).sites[0]
        assertEquals("http://host/dir/libs/x.jar", site.jar)
    }

    // ── spider 协议 JSON 解析 ───────────────────────────────────

    @Test
    fun `parse categories with filters`() {
        val json = """
            {"class":[{"type_id":"1","type_name":"电影"}],
             "filters":{"1":[{"key":"area","name":"地区","value":[{"n":"全部","v":""},{"n":"大陆","v":"大陆"}]}]}}
        """.trimIndent()
        val cats = SpiderJsonParser.parseCategories(json)
        assertEquals(1, cats.size)
        assertEquals("电影", cats[0].name)
        assertEquals(1, cats[0].filters.size)
        assertEquals(2, cats[0].filters[0].values.size)
    }

    @Test
    fun `empty class falls back to filters keys`() {
        // FishCloud 实测形态：class 为空但 filters 有完整分类索引
        val json = """{"class":[],"filters":{"1":[],"2":[],"26":[]}}"""
        val cats = SpiderJsonParser.parseCategories(json)
        assertEquals("应从 filters 键反推出分类", 3, cats.size)
        assertTrue(cats.map { it.id }.containsAll(listOf("1", "2", "26")))
    }

    @Test
    fun `parse items tolerates string score`() {
        // 实测有站点返回 vod_score = "0.0"（字符串），强转数字会抛异常导致整页归零
        val json = """
            {"list":[{"vod_id":"1","vod_name":"片名","vod_pic":"http://p/1.jpg","vod_score":"0.0"}]}
        """.trimIndent()
        val items = SpiderJsonParser.parseItems(json, "k", "站")
        assertEquals(1, items.size)
        assertEquals(0.0, items[0].score, 0.001)
        assertEquals("片名", items[0].title)
    }

    @Test
    fun `parse play sources splits lines and episodes`() {
        // 用 D 表示 $$$（避免 Kotlin 字符串模板）：TVBox 用 $$$ 分隔线路、# 分集、$ 分集名与地址
        val D = "\u0024\u0024\u0024"
        val S = "\u0024"
        val json = "{\"list\":[{" +
            "\"vod_play_from\":\"线路1" + D + "线路2\"," +
            "\"vod_play_url\":\"第1集" + S + "http://a/1.m3u8#第2集" + S + "http://a/2.m3u8" +
            D + "正片" + S + "http://b/x.mp4\"}]}"
        val srcs = SpiderJsonParser.parsePlaySources(json)
        assertEquals(2, srcs.size)
        assertEquals(2, srcs[0].episodes.size)
        assertEquals("http://a/1.m3u8", srcs[0].episodes[0].url)
        assertEquals(1, srcs[1].episodes.size)
    }

    @Test
    fun `player content with double-encoded header string`() {
        // Wogg/玩偶4K 这类 jar 回的是双重编码的字符串 header，只认对象会让请求头全丢
        val json = """{"parse":0,"url":"http://v/index.m3u8","header":"{\"Referer\":\"http://ref/\",\"User-Agent\":\"UA1\"}"}"""
        val req = SpiderJsonParser.parsePlayRequest(json, "第1集")
        assertEquals("http://v/index.m3u8", req.url)
        assertEquals("http://ref/", req.referer)
        assertEquals("UA1", req.userAgent)
    }

    @Test
    fun `player content with video scheme needs sniff`() {
        val json = """{"url":"video://http://page/play.html"}"""
        val req = SpiderJsonParser.parsePlayRequest(json, "x")
        assertEquals("http://page/play.html", req.url)
        assertTrue("video:// 前缀应标记为需嗅探", req.needsSniff)
    }

    @Test(expected = IllegalStateException::class)
    fun `empty player url carries crawler message`() {
        val json = """{"url":"","msg":"夸克盘容量不足,请购买会员扩容"}"""
        SpiderJsonParser.parsePlayRequest(json, "x")
    }

    // ── 弹幕解析 ────────────────────────────────────────────────

    @Test
    fun `parse bilibili danmaku xml sorted by time`() {
        // 故意乱序：渲染层按升序二分投喂，不排序会丢弹幕
        val xml = """
            <i><d p="10.5,1,25,16777215">second</d><d p="2.0,5,25,16711680">first</d></i>
        """.trimIndent()
        val cues = DanmakuSource.parseXml(xml)
        assertEquals(2, cues.size)
        assertEquals(2.0f, cues[0].timeSec, 0.01f)
        assertEquals("first", cues[0].text)
        assertEquals(10.5f, cues[1].timeSec, 0.01f)
    }

    @Test
    fun `parse danmaku xml with bare ampersand`() {
        // 原始弹幕常含裸 &，直接 XML 解析会抛
        val xml = """<i><d p="1,1,25,16777215">A & B</d></i>"""
        val cues = DanmakuSource.parseXml(xml)
        assertEquals(1, cues.size)
        assertTrue(cues[0].text.contains("&"))
    }

    @Test
    fun `parse dandanplay json`() {
        val json = """
            {"count":2,"comments":[
              {"p":"5.0,1,25,16777215","m":"次条"},
              {"p":"1.0,4,25,16777215","m":"首条"}
            ]}
        """.trimIndent()
        val cues = DanmakuSource.parseDandanplayJson(json)
        assertEquals(2, cues.size)
        assertEquals(1.0f, cues[0].timeSec, 0.01f)
        assertEquals(4, cues[0].mode)  // 底部弹幕
    }

    // ── 真实抓包得到的响应形态（回归夹具） ──────────────────────

    @Test
    fun `fishcloud homeContent shape has empty class but filter keys`() {
        // 真机上 csp_FishCloud 的 homeContent 实际返回（截取关键结构）：
        // class 为空数组，filters 带着分类索引，list 可能为空
        val json = """
            {"class":[],"list":[],"filters":{
              "1":[{"key":"cateId","name":"类型","value":[{"n":"全部","v":"1"},{"n":"科幻片","v":"6"}]}],
              "2":[{"key":"cateId","name":"类型","value":[{"n":"全部","v":"2"}]}],
              "26":[]
            }}
        """.trimIndent()
        val cats = SpiderJsonParser.parseCategories(json)
        assertEquals("应从 filters 键反推出 3 个分类", 3, cats.size)
        // 有筛选器的分类应带上筛选器
        val c1 = cats.first { it.id == "1" }
        assertEquals(1, c1.filters.size)
        assertEquals("类型", c1.filters[0].name)
    }

    @Test
    fun `pianDan search-placeholder detail is recognized as non-playable`() {
        // csp_PianDan 的 detailContent 实际返回：vod_play_url 是 msearch: 占位符
        val D = "\u0024\u0024\u0024"
        val S = "\u0024"
        val json = "{\"list\":[{\"vod_id\":\"msearch:可能的爱\",\"vod_name\":\"可能的爱\"," +
            "\"vod_play_from\":\"搜索\",\"vod_play_url\":\"可能的爱" + S + "msearch:可能的爱\"}]," +
            "\"parse\":0,\"jx\":0}"
        val srcs = SpiderJsonParser.parsePlaySources(json)
        assertEquals(1, srcs.size)
        assertEquals("搜索", srcs[0].name)
        // 剧集地址不是 http → 调用方应据此判定「无可播线路」，而不是硬喂播放器
        assertEquals(false, srcs[0].episodes[0].url.startsWith("http"))
    }

    @Test
    fun `wogg categoryContent empty response is well-formed`() {
        // csp_Wogg 实际返回（分类可拿到但列表空）
        val json = """{"list":[],"parse":0,"jx":0}"""
        val items = SpiderJsonParser.parseItems(json, "k", "站")
        assertEquals(0, items.size)
    }

    @Test
    fun `maccms live response shape`() {
        // 实测 cj.lziapi.com 的真实响应片段
        val json = """
            {"code":1,"msg":"数据列表","page":1,"pagecount":8190,"limit":20,
             "class":[{"type_id":1,"type_pid":0,"type_name":"电影片"}],
             "list":[{"vod_id":132306,"vod_name":"豆腐妈妈","type_id":21,"type_name":"台湾剧",
                      "vod_pic":"https://p/1.webp","vod_remarks":"更新至12集"}]}
        """.trimIndent()
        val cats = SpiderJsonParser.parseCategories(json)
        assertEquals(1, cats.size)
        assertEquals("电影片", cats[0].name)
        val items = SpiderJsonParser.parseItems(json, "lzi", "量子")
        assertEquals(1, items.size)
        assertEquals("豆腐妈妈", items[0].title)
        assertEquals("更新至12集", items[0].remarks)
    }

    @Test
    fun `maccms real play url shape`() {
        // 实测：liangzi 那条线是 /share/xxx（网页），lzm3u8 那条是 index.m3u8（真流）
        val D = "\u0024\u0024\u0024"
        val S = "\u0024"
        val json = "{\"code\":1,\"list\":[{" +
            "\"vod_play_from\":\"liangzi" + D + "lzm3u8\"," +
            "\"vod_play_url\":\"HD中字" + S + "https://v.lzcdn27.com/share/aff0a6a4" +
            D + "HD中字" + S + "https://v.lfthirtytwo.com/20261113/11850_ed8ad5cb/index.m3u8\"}]}"
        val srcs = SpiderJsonParser.parsePlaySources(json)
        assertEquals(2, srcs.size)
        assertTrue(srcs[0].episodes[0].url.contains("/share/"))
        assertTrue(srcs[1].episodes[0].url.contains(".m3u8"))
    }

    // ── 站点可用性判定（UI 的站点列表 / 搜索范围都依赖它） ──────────

    @Test
    fun `jar spider site with declared jar is playable`() {
        // 之前的判定只认 MacCMS(type=1)，把 100+ 个 csp_ 站点全标成不可播，
        // 导致首页站点列表与跨源搜索把它们整片过滤掉。
        //
        // 注：JS 脚本源最初没有运行时，判为不可用；接入 QuickJS（JsSpider/JsLoader）
        // 之后这两类必须判为可用，否则首页与搜索会把它们过滤掉（本用例曾按旧语义断言失败）。
        val json = """
            {"spider":"http://x/spider.jar;md5;abc",
             "sites":[
               {"key":"j1","name":"Jar","type":3,"api":"csp_Wogg"},
               {"key":"j2","name":"Js","type":3,"api":"csp_Foo","jar":"./foo.js"},
               {"key":"s1","name":"Script","type":3,"api":"http://x/a.js"},
               {"key":"x1","name":"Xml","type":0,"api":"http://x/api.php/provide/vod/"}
             ]}
        """.trimIndent()
        val r = TvBoxConfigParser.parse(json, "x", "http://x/")
        assertTrue(r is TvBoxConfigParser.LoadResult.Sites)
        val sites = (r as TvBoxConfigParser.LoadResult.Sites).sites

        assertTrue("有 jar 的 csp_ 站点应可用", sites[0].playable)
        assertTrue("csp_ + .js 包走 QuickJS 运行时，应可用", sites[1].playable)
        assertNull("可用站点不应带失败原因", sites[1].statusNote)
        assertTrue("http 脚本源走 QuickJS 运行时，应可用", sites[2].playable)
        assertTrue("MacCMS XML(type=0) 由内置适配器支持", sites[3].playable)

        // csp_ 既没有站内 jar、订阅也没有全局 spider → 运行时无包可加载，判不可用
        val noJar = TvBoxConfigParser.parse(
            """{"sites":[{"key":"n1","name":"NoJar","type":3,"api":"csp_NoJar"}]}""",
            "x",
            "http://x/",
        ) as TvBoxConfigParser.LoadResult.Sites
        assertFalse("csp_ 且没有任何 jar 包的站点不可用", noJar.sites[0].playable)
        assertNotNull("不可用站点必须给出原因", noJar.sites[0].statusNote)
    }

    @Test
    fun `searchable flag is honored for supported sites`() {
        val json = """
            {"sites":[
              {"key":"a","name":"A","type":1,"api":"http://a/api.php/provide/vod/"},
              {"key":"b","name":"B","type":1,"api":"http://b/api.php/provide/vod/","searchable":0}
            ]}
        """.trimIndent()
        val sites = (TvBoxConfigParser.parse(json, "x", "http://x/") as TvBoxConfigParser.LoadResult.Sites).sites
        assertTrue(sites[0].declaredSearch)
        assertFalse("searchable=0 的站点不参与跨源搜索", sites[1].declaredSearch)
    }

    // ── 封面防盗链（TVBox 的 `vod_pic@Referer=…@User-Agent=…` 约定） ──

    @Test
    fun `cover spec splits tvbox header suffix`() {
        // 豆瓣图床真实返回：整串直接当 URL 会 418，必须拆成 Referer/UA 两个请求头
        val raw = "https://img3.doubanio.com/view/photo/s_ratio_poster/public/p2935109312.jpg" +
            "@Referer=https://api.douban.com/" +
            "@User-Agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/122.0.0.0 Safari/537.36"
        val spec = parseCoverSpec(raw)
        assertNotNull(spec)
        assertEquals(
            "https://img3.doubanio.com/view/photo/s_ratio_poster/public/p2935109312.jpg",
            spec!!.url,
        )
        assertEquals("https://api.douban.com/", spec.headers["Referer"])
        assertTrue(spec.headers.getValue("User-Agent").startsWith("Mozilla/5.0"))
    }

    @Test
    fun `cover spec keeps plain and protocol relative urls`() {
        assertEquals("https://a.com/b.jpg", parseCoverSpec("https://a.com/b.jpg")!!.url)
        assertEquals("https://cdn.com/x.jpg", parseCoverSpec("//cdn.com/x.jpg")!!.url)
        assertTrue(parseCoverSpec("https://a.com/b.jpg@2x.jpg")!!.headers.isEmpty())
        assertNull(parseCoverSpec("   "))
    }

    // ── 多仓线路标记（url#line=N） ──────────────────────────────

    @Test
    fun `subscription ref parses and rewrites line marker`() {
        val parsed = SubscriptionRef.parse("http://a.com/sub.json#line=2")
        assertEquals("http://a.com/sub.json", parsed.url)
        assertEquals(2, parsed.lineIndex)

        assertEquals(0, SubscriptionRef.parse("http://a.com/sub.json").lineIndex)
        assertEquals(
            "http://a.com/sub.json#line=2",
            SubscriptionRef.withLine("http://a.com/sub.json#line=1", 2),
        )
        assertEquals(
            "http://a.com/sub.json",
            SubscriptionRef.withLine("http://a.com/sub.json#line=2", 0),
        )
    }

    // ── 订阅 JSON 注释（clun.top 的 // 注释头） ──────────────────

    @Test
    fun `subscription json comments are stripped without breaking urls`() {
        val raw = "\uFEFF// box.json\n// 自动添加注释\n" +
            "{\"sites\":[{\"api\":\"https://x.com/a?b=1\"}]} // tail\n"
        val cleaned = SubscriptionDecoder.stripJsonComments(raw)
        assertTrue(cleaned.trimStart().startsWith("{"))
        assertTrue(cleaned.contains("https://x.com/a?b=1"))
        assertFalse(cleaned.contains("自动添加注释"))

        assertEquals(
            "{\"a\":1}",
            SubscriptionDecoder.stripJsonComments("{/*c*/\"a\":1}"),
        )
    }

    // ── 演员 / 导演字段 ─────────────────────────────────────────

    @Test
    fun `people names are split on common tvbox separators`() {
        assertEquals(
            listOf("张三", "李四", "王五"),
            parsePeople(" 张三 / 李四、王五, 未知 "),
        )
        assertEquals(emptyList<String>(), parsePeople(""))
        assertEquals(listOf("A", "B"), parsePeople("A|B;A"))
    }

    @Test
    fun `spider detail parses director and actors`() {
        val detail = SpiderJsonParser.parseDetail(
            """{"list":[{"vod_director":"导演甲","vod_writer":"编剧甲 / 编剧乙","vod_actor":"张三 / 李四、未知","vod_content":"<p>剧情简介</p>"}]}"""
        )
        assertEquals("导演甲", detail.director)
        assertEquals("编剧甲 / 编剧乙", detail.writers)
        assertEquals(listOf("张三", "李四"), detail.actors)
        assertTrue(detail.content.orEmpty().contains("剧情简介"))
    }

    @Test
    fun `maccms xml credits are read from video attributes`() {
        val credits = MacCmsXml.parseCredits(
            """<rss><list><video director="导演乙" writer="编剧乙" actor="王五,赵六"><des>简介</des></video></list></rss>"""
        )
        assertEquals("导演乙", credits.director)
        assertEquals("编剧乙", credits.writers)
        assertEquals(listOf("王五", "赵六"), credits.actors)
    }
}
