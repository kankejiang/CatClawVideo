package com.catclaw.video

import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.provider.MacCmsProvider
import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.subscription.TvBoxConfigParser

/**
 * 命令行自检入口（仅 debug 版，通过 `am start -n ... --es selftest <url>` 触发）。
 *
 * <p>用途：在真机上验证「订阅解析 → 分类 → 列表 → 详情 → 播放地址」整条链路，
 * 把每一步的结果写进 logcat，避免只能靠手工点界面判断。</p>
 */
object SelfTest {

    /**
     * 播放验证：拿一条真实直链，用 ExoPlayer 实际打开并等首帧。
     *
     * <p>用法：`--es playurl &lt;视频直链&gt;`，可选 `--es playref &lt;referer&gt;`。</p>
     *
     * <p>为什么要单独测：扫描只能证明「解出了 http 地址」，但地址**能不能播**
     * 还取决于 header 透传 / HLS MIME 判定 / CDN 是否认 UA。这三处都是
     * MAUI 版真机踩坑修过的点，不实际放一遍等于没验证。</p>
     */
    fun runPlayTest(url: String, referer: String?, userAgent: String?) {
        val ctx = CatClawApp.context()
        val headers = LinkedHashMap<String, String>()
        if (!userAgent.isNullOrBlank()) headers["User-Agent"] = userAgent
        if (!referer.isNullOrBlank()) headers["Referer"] = referer
        // 坑①：header 里已有 UA 时不能再补默认 UA（否则 "UA1, UA2" 致 CDN 400）
        if (headers.keys.none { it.equals("User-Agent", true) }) {
            headers["User-Agent"] = "Mozilla/5.0 (Linux; Android 12) Chrome/124.0"
        }
        log("========== 播放验证 ==========")
        log("url: ${url.take(120)}")
        log("请求头: ${headers.keys}")

        val latch = java.util.concurrent.CountDownLatch(1)
        val firstFrame = java.util.concurrent.atomic.AtomicBoolean(false)
        val errHolder = java.util.concurrent.atomic.AtomicReference("")

        // ExoPlayer 必须在**主线程**创建与操作（否则 "Player is accessed on the wrong thread"）
        android.os.Handler(android.os.Looper.getMainLooper()).post {
            try {
                val player = buildPlayerForTest(ctx, url, headers)
                player.addListener(object : androidx.media3.common.Player.Listener {
                    override fun onRenderedFirstFrame() {
                        firstFrame.set(true)
                        latch.countDown()
                    }
                    override fun onPlaybackStateChanged(state: Int) {
                        if (state == androidx.media3.common.Player.STATE_READY) {
                            log("  STATE_READY duration=${player.duration}ms")
                        }
                    }
                    override fun onPlayerError(e: androidx.media3.common.PlaybackException) {
                        errHolder.set("${e.errorCodeName} ${e.message}")
                        latch.countDown()
                    }
                })
                player.prepare()
                player.playWhenReady = true

                // 超时兜底（主线程不能 block，用另一个线程等）
                Thread {
                    val ok = latch.await(40, java.util.concurrent.TimeUnit.SECONDS)
                    android.os.Handler(android.os.Looper.getMainLooper()).post {
                        when {
                            firstFrame.get() -> {
                                log("首帧已渲染 ✔  位置=${player.currentPosition}ms")
                                log("========== 播放验证通过 ==========")
                            }
                            !ok -> log("超时 40s 未出首帧（state=${player.playbackState}）")
                            else -> log("播放失败：${errHolder.get()}")
                        }
                        runCatching { player.release() }
                    }
                }.start()
            } catch (t: Throwable) {
                log("[playtest] 异常：${t.javaClass.simpleName}: ${t.message}")
            }
        }
    }

    /** 复用正式播放页的构建设置（header + HLS MIME），确保测的就是线上路径。 */
    private fun buildPlayerForTest(
        ctx: android.content.Context,
        url: String,
        headers: Map<String, String>,
    ): androidx.media3.exoplayer.ExoPlayer {
        val httpFactory = androidx.media3.datasource.DefaultHttpDataSource.Factory()
            .setDefaultRequestProperties(headers)
            .setAllowCrossProtocolRedirects(true)
            .setConnectTimeoutMs(15000)
            .setReadTimeoutMs(20000)
        val player = androidx.media3.exoplayer.ExoPlayer.Builder(ctx)
            .setMediaSourceFactory(
                androidx.media3.exoplayer.source.DefaultMediaSourceFactory(httpFactory)
            )
            .build()
        val lower = url.lowercase()
        val isHls = lower.contains("m3u8")
        val src = if (isHls) {
            androidx.media3.exoplayer.hls.HlsMediaSource.Factory(httpFactory)
                .createMediaSource(androidx.media3.common.MediaItem.fromUri(url))
        } else {
            androidx.media3.exoplayer.source.ProgressiveMediaSource.Factory(httpFactory)
                .createMediaSource(androidx.media3.common.MediaItem.fromUri(url))
        }
        player.setMediaSource(src)
        return player
    }

    /**
     * 批量扫描：对整份订阅里的所有站点跑「分类 → 列表 → 详情 → 播放」，输出可用率。
     *
     * <p>用法：`--es sub &lt;订阅地址&gt;`。结果同时写 logcat 与
     * `external files/sweep.txt`（111 个站点的输出会超过 logcat 环形缓冲）。</p>
     *
     * <p>这是回答「到底哪些站点能用」的唯一可靠方式 —— 单站试点容易恰好
     * 选中失效站点或漏配 ext，得出错误结论。</p>
     */
    /** QuickJS 冒烟：直接加载本地 .js 爬虫，打印 homeContent / searchContent 原始返回。 */
    fun runJsSpider(jsPath: String) {
        val ctx = CatClawApp.context()
        val dir = ctx.getExternalFilesDir(null) ?: ctx.filesDir
        val out = java.io.PrintWriter(
            java.io.OutputStreamWriter(java.io.FileOutputStream(java.io.File(dir, "jstest.txt")), "UTF-8"),
            true,
        )

        fun emit(msg: String) {
            log(msg)
            out.println(msg)
        }

        Thread {
            try {
                emit("========== JS Spider 自检 ==========")
                emit("path=$jsPath")
                com.catclaw.video.data.provider.SpiderJarRuntime.logger = { out.println("  $it") }
                emit("QuickJSContext: " + runCatching {
                    Class.forName("com.whl.quickjs.wrapper.QuickJSContext")
                }.isSuccess)
                try {
                    val direct = com.github.catvod.crawler.js.JsSpider("test_direct", jsPath, null)
                    emit("直接实例化 OK")
                    emit("direct.home=${direct.homeContent(true)?.take(800) ?: "<null>"}")
                    direct.destroy()
                } catch (t: Throwable) {
                    emit("直接实例化异常: ${t.javaClass.name}: ${t.message}")
                    t.stackTrace.take(15).forEach { emit("  at $it") }
                }
                val loader = com.github.catvod.crawler.JsLoader()
                val spider = loader.getSpider("test_js", jsPath, "", "")
                emit("实例: ${spider.javaClass.name}")
                val home = spider.homeContent(true)
                emit("homeContent=${home?.take(1500) ?: "<null>"}")
                val search = spider.searchContent("庆余年", false)
                emit("searchContent=${search?.take(1000) ?: "<null>"}")
                spider.destroy()

                // 走一遍宿主运行时（分类 / 列表 / 详情 / 播放解析）
                val rt = com.catclaw.video.data.provider.SpiderJarRuntime(ctx)
                val site = com.catclaw.video.data.model.VodSite(
                    key = "test_rt",
                    name = "测试JS源",
                    api = jsPath,
                    type = 3,
                    spiderKind = com.catclaw.video.data.model.SpiderKind.SCRIPT,
                    declaredSearch = true,
                )
                emit("runtime.canHandle=${rt.canHandle(site)}")
                val cats = rt.getCategories(site)
                emit("runtime.categories=${cats.map { it.name }}")
                if (cats.isNotEmpty()) {
                    val items = rt.getItems(site, cats.first(), 1, emptyMap())
                    emit("runtime.items=${items.map { it.title }}")
                    if (items.isNotEmpty()) {
                        val sources = rt.getPlaySources(site, items.first())
                        emit("runtime.sources=${sources.map { s -> s.name + ":" + s.episodes.size }}")
                        val ep = sources.firstOrNull()?.episodes?.firstOrNull()
                        if (ep != null) {
                            emit("runtime.play=${rt.resolvePlayUrl(site, items.first(), ep).url}")
                        }
                    }
                }
                emit("========== 结束 ==========")
            } catch (t: Throwable) {
                emit("异常: ${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(10).forEach { emit("  at $it") }
            } finally {
                out.flush()
            }
        }.start()
    }

    /** 在线字幕冒烟：搜索 → 文件列表 → 下载，结果写到 subtest.txt。 */
    fun runSubtitleSearch(title: String) {
        val ctx = CatClawApp.context()
        val dir = ctx.getExternalFilesDir(null) ?: ctx.filesDir
        val out = java.io.PrintWriter(
            java.io.OutputStreamWriter(java.io.FileOutputStream(java.io.File(dir, "subtest.txt")), "UTF-8"),
            true,
        )

        fun emit(msg: String) {
            log(msg)
            out.println(msg)
        }

        Thread {
            try {
                emit("========== 在线字幕自检 ==========")
                emit("title=$title")
                kotlinx.coroutines.runBlocking {
                    val results = com.catclaw.video.data.subtitle.SubtitleSearch.search(title)
                    emit("results=${results.size}")
                    results.take(3).forEach { emit("  ${it.name}") }
                    val first = results.firstOrNull()
                    if (first != null) {
                        val files = com.catclaw.video.data.subtitle.SubtitleSearch.files(first)
                        emit("files=${files.size}")
                        files.take(3).forEach { emit("  ${it.name}") }
                        val file = files.firstOrNull()
                        if (file != null) {
                            val saved = com.catclaw.video.data.subtitle.SubtitleSearch.download(ctx, file, title)
                            emit("downloaded=${saved.absolutePath} size=${saved.length()}")
                        }
                    }
                }
                emit("========== 结束 ==========")
            } catch (t: Throwable) {
                emit("异常: ${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(8).forEach { emit("  at $it") }
            } finally {
                out.flush()
            }
        }.start()
    }

    /** 弹幕接口冒烟：搜索列表 + 自动匹配 + 解析，结果写到 danmaku.txt。 */
    fun runDanmakuSearch(name: String, episode: String) {
        val ctx = CatClawApp.context()
        val dir = ctx.getExternalFilesDir(null) ?: ctx.filesDir
        val out = java.io.PrintWriter(
            java.io.OutputStreamWriter(java.io.FileOutputStream(java.io.File(dir, "danmaku.txt")), "UTF-8"),
            true,
        )

        fun emit(msg: String) {
            log(msg)
            out.println(msg)
        }

        Thread {
            try {
                emit("========== 弹幕自检 ==========")
                emit("name=$name episode=$episode")
                emit("api=${com.catclaw.video.data.danmaku.DanmakuApi.effectiveApi(ctx, null)}")
                val list = com.catclaw.video.data.danmaku.DanmakuApi.searchList(ctx, name, episode, null)
                emit("results=${list.size}")
                list.take(5).forEach { emit("  ${it.name}") }
                val content = com.catclaw.video.data.danmaku.DanmakuApi.search(ctx, name, episode, null)
                emit("content=${content?.length ?: 0}")
                if (!content.isNullOrBlank()) {
                    val cues = com.catclaw.video.data.danmaku.DanmakuSource.parseAny(content)
                    emit("cues=${cues.size}")
                    cues.take(3).forEach { emit("  ${it.timeSec}s ${it.text}") }
                }
                emit("========== 结束 ==========")
            } catch (t: Throwable) {
                emit("异常: ${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(8).forEach { emit("  at $it") }
            } finally {
                out.flush()
            }
        }.start()
    }

    fun runSweep(subscriptionUrl: String) {
        val ctx = CatClawApp.context()
        val dir = ctx.getExternalFilesDir(null) ?: ctx.filesDir
        val out = java.io.PrintWriter(
            java.io.OutputStreamWriter(java.io.FileOutputStream(java.io.File(dir, "sweep.txt")), "UTF-8"),
            true,
        )

        fun emit(msg: String) {
            log(msg)
            out.println(msg)
        }

        Thread {
            try {
                emit("========== 批量扫描开始 ==========")
                emit("订阅: $subscriptionUrl")

                val rt = com.catclaw.video.data.provider.SpiderJarRuntime(ctx)
                com.catclaw.video.data.provider.SpiderJarRuntime.logger = { out.println("  $it") }
                com.catclaw.video.data.provider.ProtectedJarDetector.logger = { out.println("  $it") }

                // 本地代理必须先起来并注入端口：jar 里 `com.github.catvod.Proxy` 是静态
                // 端口持有者，为 0 时网盘源会把 playerContent 变成一句「本地代理准备中」。
                val proxy = com.catclaw.video.data.provider.LocalProxyServer(rt)
                proxy.logger = { out.println("  $it") }
                val started = proxy.start()
                emit("本地代理: ${if (started) "已启动 127.0.0.1:${proxy.portOrZero()}" else "启动失败"}")
                // 已加载的 jar 也要补注入（上面 start() 之前不会有 loader，双保险）
                rt.reinjectProxyPort()

                val decoded = com.catclaw.video.data.subscription.SubscriptionDecoder.fetch(subscriptionUrl)
                val text = when (decoded) {
                    is com.catclaw.video.data.subscription.SubscriptionDecoder.Result.Ok -> decoded.text
                    is com.catclaw.video.data.subscription.SubscriptionDecoder.Result.Fail -> {
                        emit("订阅拉取失败：${decoded.message}")
                        out.flush()
                        return@Thread
                    }
                }
                val host = runCatching { java.net.URI(subscriptionUrl).host ?: "local" }.getOrDefault("local")
                val base = subscriptionUrl.substringBeforeLast('/', "")
                val parsed = com.catclaw.video.data.subscription.TvBoxConfigParser.parse(text, host, base)
                if (parsed !is com.catclaw.video.data.subscription.TvBoxConfigParser.LoadResult.Sites) {
                    emit("配置解析失败或为多仓索引")
                    out.flush()
                    return@Thread
                }
                rt.vipParseFlags = parsed.vipFlags
                val sites = parsed.sites.filter {
                    it.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR ||
                        it.spiderKind == com.catclaw.video.data.model.SpiderKind.SCRIPT
                }
                emit("共 ${parsed.sites.size} 个站点，其中爬虫 ${sites.size} 个（jar/JS）")

                var catOk = 0
                var listOk = 0
                var detailOk = 0
                var playOk = 0
                val usable = mutableListOf<String>()
                val failures = mutableListOf<String>()

                sites.forEachIndexed { idx, site ->
                    val tag = "[${idx + 1}/${sites.size}] ${site.name}"
                    val t0 = System.currentTimeMillis()
                    try {
                        val cats = rt.getCategories(site)
                        if (cats.isEmpty()) {
                            emit("$tag  CAT=0")
                            failures.add("${site.name}: 无分类")
                            return@forEachIndexed
                        }
                        catOk++

                        var items = emptyList<com.catclaw.video.data.model.VodItem>()
                        var usedCat = ""
                        for (cat in cats.take(4)) {
                            val got = rt.getItems(site, cat, 1, emptyMap())
                            if (got.isNotEmpty()) {
                                items = got
                                usedCat = cat.name
                                break
                            }
                        }
                        if (items.isEmpty()) {
                            emit("$tag  CAT=${cats.size} LIST=0  << 列表全空")
                            failures.add("${site.name}: 分类 ${cats.size} 个但列表空")
                            return@forEachIndexed
                        }
                        listOk++
                        emit("$tag  CAT=${cats.size} LIST=${items.size} ($usedCat)")

                        val first = items.first()
                        val srcs = rt.getPlaySources(site, first)
                        // 打印剧集 id 的真实形态。注意：spider 站点的剧集「地址」绝大多数
                        // 是**加密 token**（如 Wogg 的 `xxx++yyy++23`、木偶的
                        // `swl61hz36dh++f561++...`），不是 http 直链 —— 真地址要拿这个
                        // id 再调 playerContent 才解得出来。所以不能按 http 前缀筛「可播」。
                        val sampleUrls = srcs.flatMap { it.episodes.take(2) }.take(3)
                        emit("$tag    └ 线路 ${srcs.size} 样例id: " +
                            sampleUrls.joinToString(" | ") { it.url.take(50) })
                        if (srcs.isEmpty()) {
                            // dump 原始 detailContent，区分「爬虫返回空」与「解析失败」
                            val raw = rt.callRaw(site, "detailContent") { sp ->
                                sp.detailContent(listOf(first.id))
                            }
                            emit("$tag    └ 原始 detail 前300: ${raw?.take(300) ?: "<null>"}")
                            failures.add("${site.name}: 详情无线路")
                            return@forEachIndexed
                        }
                        detailOk++

                        // 逐条线路试 playerContent，直到解出 http 地址
                        var play: com.catclaw.video.data.model.PlayRequest? = null
                        var lastErr = ""
                        outer@ for (src in srcs) {
                            val ep = src.episodes.firstOrNull() ?: continue
                            try {
                                val p = rt.resolvePlayUrl(site, first, ep)
                                if (p.url.startsWith("http")) {
                                    play = p
                                    break@outer
                                }
                                lastErr = "url 非 http: ${p.url.take(40)}"
                            } catch (t: Throwable) {
                                lastErr = "${t.javaClass.simpleName}: ${t.message?.take(50)}"
                            }
                        }
                        if (play == null) {
                            emit("$tag    └ playerContent 未解出直链（$lastErr）")
                            failures.add("${site.name}: $lastErr")
                            return@forEachIndexed
                        }
                        playOk++
                        usable.add(site.name)
                        emit("$tag    └ PLAY OK ${play.url.take(90)}")
                    } catch (t: Throwable) {
                        emit("$tag  ERR ${t.javaClass.simpleName}: ${t.message?.take(100)}")
                        failures.add("${site.name}: ${t.message?.take(60)}")
                    }
                }

                emit("========== 扫描汇总 ==========")
                emit("站点总数: ${sites.size}")
                emit("分类可用: $catOk")
                emit("列表可用: $listOk")
                emit("详情可用: $detailOk")
                emit("播放可用: $playOk")
                emit("完全可用: ${usable.joinToString(", ")}")
                emit("失败明细:")
                failures.forEach { emit("  - $it") }
                out.flush()
            } catch (t: Throwable) {
                emit("[sweep] 异常：${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(6).forEach { emit("        at $it") }
                out.flush()
            }
        }.start()
    }

    /**
     * spider jar 专项自检：直接构造一个 csp_ 站点，验证
     * 「下载 jar → 加固检测 → Init 初始化 → 实例化 → 接口调用」整条链。
     *
     * <p>用法：`--es spider <jarUrl> --es csp <类名，如 PianDan>`</p>
     */
    fun runSpider(jarUrl: String, cspName: String, ext: String?) {
        Thread {
            try {
                log("========== spider 自检开始 ==========")
                log("jar: $jarUrl")
                log("csp: csp_$cspName")
                val ctx = CatClawApp.context()
                val rt = com.catclaw.video.data.provider.SpiderJarRuntime(ctx)
                com.catclaw.video.data.provider.SpiderJarRuntime.logger = { log("  $it") }
                com.catclaw.video.data.provider.ProtectedJarDetector.logger = { log("  $it") }

                // ★ 本地代理必须在加载 jar 之前启动：jar 自带的 `com.github.catvod.spider.Proxy`
                //   是静态端口持有者，为 0 时网盘/网盘类源会把 playerContent 变成
                //   「本地代理准备中，请稍后重试」（实测 Bili 就卡在这里）。
                val proxy = com.catclaw.video.data.provider.LocalProxyServer(rt)
                proxy.logger = { log("  $it") }
                log("本地代理: ${if (proxy.start()) "已启动 127.0.0.1:${proxy.portOrZero()}" else "启动失败"}")

                val site = VodSite(
                    key = "selftest_$cspName",
                    name = cspName,
                    api = "csp_$cspName",
                    type = 3,
                    ext = ext ?: "",
                    subscriptionName = "selftest",
                    jar = jarUrl,
                    spiderKind = com.catclaw.video.data.model.SpiderKind.JAR,
                )

                log("[1/4] 拉分类（会触发 jar 下载 + 加固检测 + Init 初始化）…")
                val cats = rt.getCategories(site)
                log("[1/4] 分类：${cats.size} 个 -> ${cats.take(8).joinToString { "${it.name}[${it.id}]" }}")
                if (cats.isEmpty()) {
                    // 打印原始 homeContent，区分「爬虫返回空」与「解析器漏字段」
                    runCatching {
                        val raw = rt.callRaw(site, "homeContent") { sp -> sp.homeContent(true) }
                        log("[1/4] 原始 homeContent（前 800 字）：")
                        log("       ${raw?.take(800) ?: "<null>"}")
                    }.onFailure { log("       原始调用失败：${it.message}") }
                    log("[1/4] 分类为空 —— 站点失效或加固初始化未通过")
                    return@Thread
                }

                log("[2/4] 拉列表…")
                // 逐个分类试：首位分类常是特殊入口（如「臻彩视觉」聚合页），
                // 普通分类（电影/剧集）才是内容列表
                var items: List<VodItem> = emptyList()
                var usedCat = cats.first()
                for (cat in cats.take(6)) {
                    val got = rt.getItems(site, cat, 1, emptyMap())
                    log("       分类「${cat.name}」(${cat.id}) -> ${got.size} 条")
                    if (got.isNotEmpty()) {
                        items = got
                        usedCat = cat
                        break
                    }
                }
                if (items.isEmpty()) {
                    runCatching {
                        val raw = rt.callRaw(site, "categoryContent") { sp ->
                            sp.categoryContent(cats.first().id, "1", true, HashMap())
                        }
                        log("[2/4] 原始 categoryContent（前 500 字）：")
                        log("       ${raw?.take(500) ?: "<null>"}")
                    }.onFailure { log("       原始调用失败：${it.message}") }
                }
                log("[2/4] 列表：${items.size} 条 -> ${items.take(5).joinToString { it.title }}")
                if (items.isEmpty()) return@Thread

                log("[3/4] 拉详情…")
                // 逐条尝试，优先找「非搜索线」且有剧集的条目
                // 注意：spider 站点的剧集 id 多为加密 token（如 Bili 的 `pgc@...`），
                // 不是 http 直链 —— 判「可播」必须真正调 playerContent，不能按 http 前缀筛。
                var picked: Pair<VodItem, List<com.catclaw.video.data.model.VodPlaySource>>? = null
                for (cand in items.take(8)) {
                    val srcs = runCatching { rt.getPlaySources(site, cand) }.getOrDefault(emptyList())
                    if (srcs.isEmpty()) continue
                    log("       《${cand.title}》线路：${srcs.joinToString { s -> "${s.name}(${s.episodes.size}集)" }}")
                    if (srcs.any { it.episodes.isNotEmpty() }) {
                        picked = cand to srcs
                        break
                    }
                }
                if (picked == null) {
                    log("[3/4] 前 8 条都没有线路")
                    return@Thread
                }
                log("[3/4] 详情 OK：《${picked.first.title}》${picked.second.size} 条线路")

                log("[4/4] 取播放地址…")
                var play: com.catclaw.video.data.model.PlayRequest? = null
                var lastErr = ""
                outer@ for (src in picked.second) {
                    val ep = src.episodes.firstOrNull() ?: continue
                    try {
                        val p = rt.resolvePlayUrl(site, picked.first, ep)
                        if (p.url.startsWith("http")) {
                            log("       线路=${src.name} 集=${ep.name}")
                            play = p
                            break@outer
                        }
                        lastErr = "url 非 http: ${p.url.take(40)}"
                    } catch (t: Throwable) {
                        lastErr = "${t.javaClass.simpleName}: ${t.message?.take(60)}"
                    }
                }
                if (play == null) {
                    log("[4/4] playerContent 未解出直链：$lastErr")
                    return@Thread
                }
                log("[4/4] 播放地址：${play.url.take(150)}")
                if (play.headers.isNotEmpty()) log("      请求头：${play.headers.keys}")
                log("========== spider 自检通过 ==========")
            } catch (t: Throwable) {
                log("[spider selftest] 异常：${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(8).forEach { log("        at $it") }
            }
        }.start()
    }

    fun run(rawUrl: String) {
        Thread {
            try {
                log("========== 自检开始 ==========")
                log("订阅: $rawUrl")

                // ① 解密/拉取
                val decoded = SubscriptionDecoder.fetch(rawUrl)
                val text = when (decoded) {
                    is SubscriptionDecoder.Result.Ok -> {
                        log("[1/6] 订阅拉取 OK（${decoded.text.length} 字节）")
                        decoded.text
                    }
                    is SubscriptionDecoder.Result.Fail -> {
                        log("[1/6] 订阅拉取 FAIL: ${decoded.message}")
                        return@Thread
                    }
                }

                // ② 解析配置
                val host = runCatching { java.net.URI(rawUrl).host ?: "local" }.getOrDefault("local")
                val base = rawUrl.substringBeforeLast('/', "").let { if (it.isEmpty()) rawUrl else "$it/" }
                val sites = when (val p = TvBoxConfigParser.parse(text, host, base)) {
                    is TvBoxConfigParser.LoadResult.Sites -> p.sites
                    is TvBoxConfigParser.LoadResult.Lines -> {
                        log("[2/6] 检测到多仓：${p.lines.size} 条线路，取第 0 条")
                        emptyList<VodSite>()
                    }
                    is TvBoxConfigParser.LoadResult.Fail -> {
                        log("[2/6] 配置解析 FAIL: ${p.message}")
                        return@Thread
                    }
                }
                log("[2/6] 站点解析 OK：共 ${sites.size} 个，可播 ${sites.count { it.playable }}")
                sites.take(5).forEach { log("        · ${it.name} type=${it.type} kind=${it.spiderKind} ${it.statusNote ?: ""}") }

                val site = sites.firstOrNull { it.playable } ?: run {
                    log("[2/6] 没有可播站点，停止")
                    return@Thread
                }

                // ③ 分类（按站点类型分派：spider 站点走 jar 运行时）
                val mac = MacCmsProvider()
                val cats = if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR) {
                    log("[3/6] 这是 spider 站点（${site.api}），走 jar 运行时")
                    val rt = com.catclaw.video.data.provider.SpiderJarRuntime(
                        com.catclaw.video.CatClawApp.context()
                    )
                    com.catclaw.video.data.provider.SpiderJarRuntime.logger = { m -> log("        $m") }
                    com.catclaw.video.data.provider.ProtectedJarDetector.logger = { m -> log("        $m") }
                    rt.getCategories(site)
                } else {
                    mac.getCategories(site)
                }
                log("[3/6] 分类 OK：${cats.size} 个 -> ${cats.take(6).joinToString { it.name }}")
                if (cats.isEmpty()) return@Thread

                // ④ 列表
                val items: List<VodItem> = if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR) {
                    com.catclaw.video.data.provider.SpiderJarRuntime(
                        com.catclaw.video.CatClawApp.context()
                    ).getItems(site, cats.first(), 1, emptyMap())
                } else {
                    mac.getItems(site, cats.first(), 1)
                }
                log("[4/6] 列表 OK：${items.size} 条 -> ${items.take(3).joinToString { it.title }}")
                if (items.isEmpty()) return@Thread

                // ⑤ 详情
                val resolver: (VodItem) -> List<com.catclaw.video.data.model.VodPlaySource> = { it ->
                    if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR) {
                        com.catclaw.video.data.provider.SpiderJarRuntime(
                            com.catclaw.video.CatClawApp.context()
                        ).getPlaySources(site, it)
                    } else {
                        mac.getPlaySources(site, it)
                    }
                }
                val sources = items.asSequence()
                    .take(3)
                    .mapNotNull { it to resolver(it) }
                    .firstOrNull { it.second.isNotEmpty() }
                if (sources == null) {
                    log("[5/6] 详情 FAIL：前 3 条都没有线路")
                    return@Thread
                }
                val (item, playSources) = sources
                log("[5/6] 详情 OK：《${item.title}》${playSources.size} 条线路，首线路 ${playSources[0].episodes.size} 集")

                // ⑥ 播放地址
                val ep = playSources[0].episodes.firstOrNull()
                if (ep == null) {
                    log("[6/6] 首线路没有剧集")
                    return@Thread
                }
                val play = if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.JAR) {
                    com.catclaw.video.data.provider.SpiderJarRuntime(
                        com.catclaw.video.CatClawApp.context()
                    ).resolvePlayUrl(site, item, ep)
                } else {
                    mac.resolvePlayUrl(site, ep)
                }
                log("[6/6] 播放地址 OK：${ep.name} -> ${play.url.take(120)}")
                log("========== 自检全部通过 ==========")
            } catch (t: Throwable) {
                log("[selftest] 异常：${t.javaClass.simpleName}: ${t.message}")
                t.stackTrace.take(6).forEach { log("        at $it") }
            }
        }.start()
    }

    private fun log(msg: String) = android.util.Log.i("CatClawSelfTest", msg)
}
