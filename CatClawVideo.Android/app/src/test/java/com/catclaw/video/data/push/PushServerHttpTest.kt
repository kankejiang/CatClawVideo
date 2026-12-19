package com.catclaw.video.data.push

import com.google.gson.JsonParser
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

/**
 * 局域网推送服务的真实 HTTP 回归：POST 表单解析、订阅结果 JSON、多仓选线与 TVBox 兼容接口。
 *
 * <p>用 NanoHTTPD 起在本机回环上，验证网页实际发出的请求形态，避免只测纯函数而漏掉路由。</p>
 */
class PushServerHttpTest {

    private class FakeListener : PushServer.Listener {
        var pushedUrl: String? = null
        var pushedTitle: String? = null
        var searched: String? = null
        var configUrl: String? = null
        var liveUrl: String? = null
        var danmuUrl: String? = null
        var lastDisplayName: String? = null
        var lastLineIndex: Int? = null

        override fun onPush(url: String, title: String) {
            pushedUrl = url
            pushedTitle = title
        }

        override fun onSearch(keyword: String) {
            searched = keyword
        }

        override fun onConfig(url: String) {
            configUrl = url
        }

        override fun onLiveApi(url: String) {
            liveUrl = url
        }

        override fun onDanmuApi(url: String) {
            danmuUrl = url
        }

        override fun mediaJson(): String = """{"title":"测试影片","state":3}"""

        override fun pageHtml(): String = "<!doctype html><title>站点推送</title>"

        override fun webAsset(name: String): String? = when (name) {
            "push.css" -> "body{color:#fff}"
            "push.js" -> "console.log('ok')"
            else -> null
        }

        override fun statusJson(): String =
            """{"subscriptionConfigured":true,"subscription":"测试源","siteTotal":12,"sitePlayable":9,"activeSite":"站点A"}"""

        override suspend fun pushSubscription(
            rawUrl: String,
            displayName: String,
            lineIndex: Int?,
        ): SubscriptionPushResult {
            lastDisplayName = displayName
            lastLineIndex = lineIndex
            if (rawUrl.contains("multi") && lineIndex == null) {
                return SubscriptionPushResult.ChooseLine(
                    listOf(
                        PushLineOption(0, "主线路"),
                        PushLineOption(1, "备线路"),
                    )
                )
            }
            if (rawUrl.contains("broken")) {
                return SubscriptionPushResult.Failed("配置不是合法 JSON")
            }
            return SubscriptionPushResult.Loaded(
                subscriptionName = displayName.ifBlank { "测试源" },
                lineIndex = lineIndex ?: 0,
                total = 12,
                playable = 9,
                activeSite = "站点A",
                previewSites = listOf("站点A", "站点B"),
            )
        }
    }

    private lateinit var listener: FakeListener
    private var port: Int = 0

    @Before
    fun setUp() {
        listener = FakeListener()
        val address = PushServer.start(listener) ?: error("push server should start")
        assertTrue("push server address should not be blank", address.isNotBlank())
        port = PushWebRules.sourcePageUrl(address).substringAfterLast(':').substringBefore('/').toInt()
    }

    @After
    fun tearDown() {
        PushServer.stop()
    }

    @Test
    fun `web portal and static assets are served`() {
        val page = request("/push?tab=source")
        assertEquals(200, page.first)
        assertTrue(page.second.contains("text/html"))
        assertTrue(page.third.contains("站点推送"))

        val css = request("/assets/push.css")
        assertEquals(200, css.first)
        assertTrue(css.second.contains("text/css"))
        assertTrue(css.third.contains("#fff"))

        val script = request("/assets/push.js")
        assertEquals(200, script.first)
        assertTrue(script.second.contains("javascript"))
        assertTrue(script.third.contains("console.log"))
    }

    @Test
    fun `status and media include tv state and capability flags`() {
        val status = request("/api/status")
        assertEquals(200, status.first)
        val obj = JsonParser.parseString(status.third).asJsonObject
        assertTrue(obj["running"].asBoolean)
        assertTrue(obj["subscriptionPush"].asBoolean)
        assertEquals("测试源", obj["subscription"].asString)
        assertEquals(9, obj["sitePlayable"].asInt)
        assertEquals("站点A", obj["activeSite"].asString)

        val media = request("/media")
        assertEquals(200, media.first)
        assertEquals("测试影片", JsonParser.parseString(media.third).asJsonObject["title"].asString)
    }

    @Test
    fun `subscription post handles loaded multi-line and failure results`() {
        val loaded = post(
            "/api/subscription",
            "url=" + enc("https://example.com/tvbox.json") +
                "&name=" + enc("客厅主力源") +
                "&line=1",
        )
        assertEquals(200, loaded.first)
        val loadedJson = JsonParser.parseString(loaded.third).asJsonObject
        assertTrue(loadedJson["ok"].asBoolean)
        assertEquals("loaded", loadedJson["code"].asString)
        assertEquals("客厅主力源", loadedJson["subscription"].asJsonObject["name"].asString)
        assertEquals(1, loadedJson["subscription"].asJsonObject["lineIndex"].asInt)
        assertEquals(12, loadedJson["stats"].asJsonObject["total"].asInt)
        assertEquals(9, loadedJson["stats"].asJsonObject["playable"].asInt)
        assertEquals("站点A", loadedJson["sites"].asJsonArray[0].asString)
        assertEquals("客厅主力源", listener.lastDisplayName)
        assertEquals(1, listener.lastLineIndex)

        val multi = post(
            "/api/subscription",
            "url=" + enc("https://example.com/multi.json"),
        )
        assertEquals(200, multi.first)
        val multiJson = JsonParser.parseString(multi.third).asJsonObject
        assertFalse(multiJson["ok"].asBoolean)
        assertEquals("choose_line", multiJson["code"].asString)
        assertEquals(2, multiJson["lines"].asJsonArray.size())
        assertEquals("备线路", multiJson["lines"].asJsonArray[1].asJsonObject["name"].asString)

        val failed = post(
            "/api/subscription",
            "url=" + enc("https://example.com/broken.json"),
        )
        assertEquals(400, failed.first)
        val failedJson = JsonParser.parseString(failed.third).asJsonObject
        assertEquals("load_failed", failedJson["code"].asString)
        assertEquals("配置不是合法 JSON", failedJson["message"].asString)

        val invalid = post("/api/subscription", "url=" + enc("ftp://example.com/a.json"))
        assertEquals(400, invalid.first)
        assertEquals("invalid_url", JsonParser.parseString(invalid.third).asJsonObject["code"].asString)
    }

    @Test
    fun `legacy tvbox action endpoints still accept form data`() {
        val search = post("/api/search", "title=" + enc("凡人修仙传"))
        assertEquals(200, search.first)
        assertEquals("凡人修仙传", listener.searched)

        val push = post(
            "/api/push",
            "url=" + enc("https://example.com/video.m3u8") + "&title=" + enc("测试影片"),
        )
        assertEquals(200, push.first)
        assertEquals("https://example.com/video.m3u8", listener.pushedUrl)
        assertEquals("测试影片", listener.pushedTitle)

        val action = post("/action", "do=api&url=" + enc("https://example.com/tvbox.json"))
        assertEquals(200, action.first)
        assertEquals("https://example.com/tvbox.json", listener.configUrl)

        val setting = post(
            "/action",
            "do=setting&text=" + enc("https://example.com/new.json") + "&name=" + enc("新配置"),
        )
        assertEquals(200, setting.first)
        assertEquals("https://example.com/new.json", listener.configUrl)

        val live = post("/action", "do=liveApi&url=" + enc("https://example.com/live.m3u"))
        assertEquals(200, live.first)
        assertEquals("https://example.com/live.m3u", listener.liveUrl)

        val danmu = post("/action", "do=danmuApi&url=")
        assertEquals(200, danmu.first)
        assertEquals("", listener.danmuUrl)
    }

    private fun enc(value: String): String = URLEncoder.encode(value, "UTF-8")

    private fun request(path: String, method: String = "GET", body: String? = null): Triple<Int, String, String> {
        val connection = URL("http://127.0.0.1:$port$path").openConnection() as HttpURLConnection
        connection.requestMethod = method
        connection.connectTimeout = 5000
        connection.readTimeout = 15000
        connection.instanceFollowRedirects = false
        if (body != null) {
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/x-www-form-urlencoded;charset=UTF-8")
            connection.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }
        }
        val status = connection.responseCode
        val stream = if (status in 200..299) connection.inputStream else connection.errorStream
        val text = stream?.bufferedReader(Charsets.UTF_8)?.use { it.readText() }.orEmpty()
        val contentType = connection.contentType.orEmpty()
        connection.disconnect()
        return Triple(status, contentType, text)
    }

    private fun post(path: String, body: String): Triple<Int, String, String> =
        request(path, method = "POST", body = body)
}
