package com.catclaw.video.data.provider

import android.content.Context
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodDetail
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.net.Http
import com.github.catvod.crawler.Spider
import com.github.catvod.crawler.SpiderApi
import com.google.gson.JsonParser
import dalvik.system.DexClassLoader
import java.io.File
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.locks.ReentrantLock

/**
 * TVBox spider jar/dex 运行时（移植自 MAUI 版 `DexSpiderRuntime`，51 KB 的那块核心逻辑）。
 *
 * <p>这是整个安卓端最重的一段，原版注释里记录的每条约束都是真机踩出来的，这里逐条保留：</p>
 *
 * <ol>
 *   <li><b>缓存文件不能只判存在</b>：曾有 0 字节缓存被当成有效 jar 交给 ART，
 *       直接 abort。必须校验文件头是 zip 的 `PK`。</li>
 *   <li><b>要剥伪装头</b>：大量 spider 包伪装成 `.jpg`，真实 zip 从 `PK` 才开始。</li>
 *   <li><b>dex 必须落盘且只读</b>：Android 10+ 的 W^X 拒绝从可写文件加载 dex。</li>
 *   <li><b>DexClassLoader 的 parent 必须是 App 自身 ClassLoader</b>：否则找不到
 *       宿主编译进去的 `com.github.catvod.crawler.Spider` 等桩类，抛 NoClassDefFoundError。</li>
 *   <li><b>三级锁</b>：站点级 → jar 级 → 实例级。jar 级锁是必需的——多个站点共用同一个
 *       jar 时都会往**同一个 Init 静态单例**写字段，交错执行会让 Guard 壳读到 null 而 abort。</li>
 *   <li><b>调用顺序固定</b>：`siteKey` → `initApi(SpiderApi)` → `init(Context, ext)`，
 *       严格对齐 TVBox 的 `JarLoader.getSpider()`。</li>
 * </ol>
 */
class SpiderJarRuntime(private val context: Context) {

    /** 加固包检测与初始化（FishGuard / NP 系）——必须在实例化爬虫之前跑。 */
    private val detector = ProtectedJarDetector(context).also { d ->
        // 前台 Activity 访问器：加固包的网盘配置对话框需要 Activity token
        d.currentActivity = {
            try {
                com.catclaw.video.CurrentActivityHolder.get()
            } catch (_: Throwable) {
                null
            }
        }
    }

    init {
        // 把宿主的日志出口接给检测器，方便排查「为什么这个站点起不来」
        ProtectedJarDetector.logger = { msg -> log(msg) }
    }

    /** 已加载的爬虫实例，key = 站点 key。 */
    private val instances = ConcurrentHashMap<String, Spider>()

    /** 站点级初始化锁（同一个站点不并发 init）。 */
    private val siteGates = ConcurrentHashMap<String, ReentrantLock>()

    /** jar 级初始化锁（同一个 jar 文件不并发 init——共用静态单例）。 */
    private val jarGates = ConcurrentHashMap<String, ReentrantLock>()

    /** 已就绪的 jar 路径（key = jar 绝对路径，value = DexClassLoader）。 */
    private val loaders = ConcurrentHashMap<String, DexClassLoader>()

    /** QuickJS 脚本爬虫加载器（对齐 TVBox ApiConfig.jsLoader）。 */
    private val jsLoader = com.github.catvod.crawler.JsLoader()

    fun canHandle(site: VodSite): Boolean = when (site.spiderKind) {
        com.catclaw.video.data.model.SpiderKind.JAR ->
            site.type == 3 && site.api.startsWith("csp_", ignoreCase = true)
        com.catclaw.video.data.model.SpiderKind.SCRIPT -> jsApiOf(site) != null
        // Python 源：宿主已内置 Chaquopy + TVBox pyramid 运行时
        com.catclaw.video.data.model.SpiderKind.PYTHON ->
            site.api.endsWith(".py", ignoreCase = true) ||
                site.api.contains(".py?", ignoreCase = true)
        com.catclaw.video.data.model.SpiderKind.NODE ->
            com.catclaw.video.data.provider.NodeCatRuntime.isNodeSite(site)
        else -> false
    }

    /** JS 源的脚本地址：优先 api 本身；`csp_ + jar=.js` 形态回退到 jar。 */
    private fun jsApiOf(site: VodSite): String? {
        val api = site.api
        if (api.endsWith(".js", true) || api.contains(".js?", true)) return api
        val pkg = site.jar?.substringBefore(';')?.trim()
        if (!pkg.isNullOrBlank() &&
            (pkg.endsWith(".js", true) || pkg.contains(".js?", true))
        ) {
            return pkg
        }
        return null
    }

    fun isReady(): Boolean = true

    // ── 对外 API ────────────────────────────────────────────────

    fun getCategories(site: VodSite): List<VodCategory> {
        val gate = homeGates.getOrPut(site.key) { java.util.concurrent.locks.ReentrantLock() }
        gate.lock()
        try {
            fun fetchOnce(): Pair<String, List<VodCategory>>? {
                val json = call(site, "homeContent") { spider ->
                    // 对齐 TVBox SourceViewModel:281 —— 恒传 true。
                    // 传 false 时不少爬虫会跳过「加载完整分类 + 筛选器」分支，
                    // 表现为分类表为空或只有一级分类。
                    spider.homeContent(true)
                } ?: return null
                return json to SpiderJsonParser.parseCategories(json)
            }

            val first = fetchOnce()
            first?.let { lastHome = HomeSnapshot(site.key, it.first) }
            if (first != null && first.second.isNotEmpty()) {
                log("[spider] ${site.name}.homeContent 分类 ${first.second.size} 个")
                return first.second
            }

            // 冷启动首访偶发超时/空分类（真机实测玩偶类站点），与 detailContent 一样补一次重试。
            log(
                "[spider] ${site.name}.homeContent 首次为空（" +
                    (if (first == null) "超时/异常" else "无分类") + "），重试一次",
            )
            val retry = fetchOnce()
            retry?.let { lastHome = HomeSnapshot(site.key, it.first) }
            val cats = retry?.second.orEmpty()
            if (cats.isEmpty()) {
                log("[spider] ${site.name}.homeContent 仍无分类，站点接口可能已失效")
            } else {
                log("[spider] ${site.name}.homeContent 重试成功，分类 ${cats.size} 个")
            }
            return cats
        } finally {
            gate.unlock()
        }
    }

    /**
     * 首页推荐内容（`homeContent` 返回里的 `list`）。
     *
     * <p>对「分类为空但 list 有内容」的站点（实测 FishCloud 返回 50KB 的 list），
     * 这是唯一能展示内容的入口 —— TVBox 的「首页推荐」用的正是它。</p>
     */
    fun getHomeRecommend(site: VodSite): List<VodItem> {
        // 缓存必须带 siteKey：首页/详情会并发拉多个站点，只按「最近一次」取会把
        // A 站的首页内容当成 B 站的展示出来。
        val gate = homeGates.getOrPut(site.key) { java.util.concurrent.locks.ReentrantLock() }
        gate.lock()
        try {
            val json = lastHome?.takeIf { it.siteKey == site.key }?.json
                ?: call(site, "homeContent") { it.homeContent(true) }
                ?: return emptyList()
            lastHome = HomeSnapshot(site.key, json)
            return SpiderJsonParser.parseItems(json, site.key, site.name)
        } finally {
            gate.unlock()
        }
    }

    /** 首页轮播/推荐位（TVBox `homeVideoContent`，部分站点只在这里给推荐）。 */
    fun getHomeBanner(site: VodSite): List<VodItem> {
        val json = call(site, "homeVideoContent") { it.homeVideoContent() } ?: return emptyList()
        return SpiderJsonParser.parseItems(json, site.key, site.name)
    }

    /** 最近一次 homeContent 原始返回（首页推荐与分类共用同一次请求，避免重复打网络）。 */
    private data class HomeSnapshot(val siteKey: String, val json: String)

    @Volatile
    private var lastHome: HomeSnapshot? = null

    /**
     * 每个站点一把 homeContent 锁。
     *
     * <p>冷启动时「拉分类」「首页推荐」「首屏列表」三处会并发触发 homeContent，
     * 同一个 jar 爬虫被同一条线路并行调三次，慢站点（玩偶类）经常前两次空/超时，
     * 表现就是首屏「加载失败」。这里串行化并复用 [lastHome]：后来的调用等前一个
     * 拿到结果后直接读缓存。</p>
     */
    private val homeGates =
        java.util.concurrent.ConcurrentHashMap<String, java.util.concurrent.locks.ReentrantLock>()

    fun getItems(
        site: VodSite,
        category: VodCategory,
        page: Int,
        filter: Map<String, String>,
    ): List<VodItem> {
        val block: (Spider) -> String? = { spider ->
            // 参数语义对齐 TVBox SourceViewModel:500 — `sp.categoryContent(id, page, true, filterMap)`。
            // 第三个参数在原版**恒为 true**（表示「请求带筛选能力」），不是「本次是否筛选」；
            // 传 false 会让部分爬虫走「不支持筛选」分支直接返回空列表。
            spider.categoryContent(
                category.id,
                page.toString(),
                true,
                HashMap(filter),
            )
        }
        fun fetchOnce(): List<VodItem> {
            val json = call(site, "categoryContent", block) ?: return emptyList()
            return SpiderJsonParser.parseItems(json, site.key, site.name)
        }

        val first = fetchOnce()
        if (first.isNotEmpty()) {
            log("[spider] ${site.name}.categoryContent 第 $page 页 ${first.size} 条")
            return first
        }

        // ★ 加固包/慢站点偶发「首次空、重进就有」（实测玩偶哥哥「电影」）。
        //   两种失败形态都要重试：返回空表，以及 call 超时/抛异常返回 null。
        //   只在首屏（page=1 且无筛选）重试，翻页空结果属于正常语义。
        if (page != 1 || filter.isNotEmpty()) return first
        log("[spider] ${site.name}.categoryContent 首次为空/超时（tid=${category.id}），重试一次")
        return fetchOnce()
    }

    fun search(site: VodSite, keyword: String): List<VodItem> {
        val json = call(site, "searchContent") { spider ->
            // 对齐 TVBox SourceViewModel:969/1081 —— 实际只调两参版本
            // `searchContent(key, quick)`。三参版本在原版里从未被调用，
            // 而部分爬虫的三参重写是半成品（读不到 pg 就返回空）。
            spider.searchContent(keyword, false)
        } ?: return emptyList()
        return SpiderJsonParser.parseItems(json, site.key, site.name)
    }

    fun getDetail(site: VodSite, item: VodItem): VodDetail {
        val block: (Spider) -> String? = { spider ->
            // detailContent 收的是 List<String>，必须传真正的列表而不是把 id 包成字符串
            spider.detailContent(listOf(item.id))
        }
        fun fetchOnce(): VodDetail {
            val json = call(site, "detailContent", block) ?: return VodDetail()
            return SpiderJsonParser.parseDetail(json)
        }

        val first = fetchOnce()
        if (first.sources.isNotEmpty()) return first

        // 加固包首访偶发空（真机实测：冷启动后第一次进详情常报「没有可播放线路」，
        // 重试/重进即好）。详情是播放唯一入口，这里补一次重试。
        log("[spider] ${site.name}.detailContent 首次为空（id=${item.id}），重试一次")
        return fetchOnce().let { retry ->
            log("[spider] ${site.name}.detailContent 重试结果：线路 ${retry.sources.size} 条")
            if (retry.sources.isNotEmpty() || retry.content != null) retry else first
        }
    }

    fun getPlaySources(site: VodSite, item: VodItem): List<VodPlaySource> =
        getDetail(site, item).sources

    /**
     * 操作入口（TVBox `doAction` 语义）：扫码登录 / 网盘配置 / 清除 Cookie 等。
     *
     * <p>这类卡片带 `action` 字段而不是播放地址，交给爬虫自己处理；加固包会
     * 通过前台 Activity 弹出原生对话框或二维码。</p>
     */
    fun action(site: VodSite, actionJson: String): String? {
        val result = call(site, "action") { spider -> spider.action(actionJson) }
        log(
            "[spider] ${site.name}.action(${actionJson.take(80)}) → " +
                (result?.take(300) ?: "null")
        )
        return result
    }

    fun resolvePlayUrl(site: VodSite, item: VodItem, episode: VodEpisode): PlayRequest {        val flag = episode.flag ?: ""
        val json = call(site, "playerContent") { spider ->
            // 第三参是「VIP 解析器 flag 列表」，来自订阅顶层 `flags` 字段
            // （TVBox: ApiConfig.vipParseFlags）。原版实现在这里传空列表会让
            // 部分爬虫直接走空分支返回 ""——必须传订阅声明的 flags。
            spider.playerContent(flag, episode.url, vipParseFlags)
        }
        if (json.isNullOrBlank()) {
            // 诊断信息进日志；抛给 UI 的文案只保留用户能理解的因果
            log("[spider] ${site.name}.playerContent 为空（lineFlag=$flag, vipFlags=${vipParseFlags.size}）")
            throw IllegalStateException("这条线路没有返回可播放地址，可能需要 VIP 或解析服务；换一条线路试试")
        }
        return SpiderJsonParser.parsePlayRequest(json, episode.name).copy(flag = flag)
    }

    /**
     * 订阅顶层 `flags` 声明的 VIP 解析器列表（TVBox `ApiConfig.vipParseFlags`）。
     * 由订阅加载时写入，爬虫 `playerContent` 的第三参就是它。
     */
    @Volatile
    var vipParseFlags: List<String> = emptyList()

    /**
     * 调试用：直接返回某个协议方法的原始 JSON（不解析）。
     * 排查「解析出来是空」时先看爬虫到底回了什么，避免盲目改解析器。
     */
    fun <T> callRaw(site: VodSite, op: String, block: (Spider) -> T?): String? {
        val result = call(site, op, block)
        return result?.toString()
    }

    // ── 调用骨架 ────────────────────────────────────────────────

    /**
     * 取（必要时初始化）站点爬虫实例，执行 [block]。
     *
     * <p><b>必须带超时</b>：第三方 jar 会做网络请求，且部分接口（如 B 站未登录的
     * detailContent）会无限等待。原版 TVBox 用
     * `future.get(timeoutSeconds, SECONDS)` 包住每次协议调用；不设超时的话
     * 整个扫描/播放会被一个站点永久拖死（实测 csp_Bili 卡 4 分钟无返回）。</p>
     */
    private fun <T> call(site: VodSite, op: String, block: (Spider) -> T?): T? {
        val spider = try {
            ensureSpider(site)
        } catch (t: Throwable) {
            log("[spider] ${site.name} 初始化失败：${t.javaClass.simpleName}: ${t.message}")
            return null
        }
        // 站点可在订阅里声明 timeout；默认 20s（对齐原版 getPlayTimeoutSeconds 量级）
        val timeoutSec = (site.timeoutSeconds ?: DEFAULT_CALL_TIMEOUT_SEC).coerceIn(5, 120)
        val task = java.util.concurrent.FutureTask<T?> { block(spider) }
        val executor = java.util.concurrent.Executors.newSingleThreadExecutor { r ->
            Thread(r, "spider-${site.key}").apply { isDaemon = true }
        }
        return try {
            executor.submit(task)
            task.get(timeoutSec.toLong(), java.util.concurrent.TimeUnit.SECONDS)
        } catch (e: java.util.concurrent.TimeoutException) {
            task.cancel(true)
            log("[spider] ${site.name}.$op 超时（${timeoutSec}s）")
            null
        } catch (t: Throwable) {
            val cause = (t as? java.util.concurrent.ExecutionException)?.cause ?: t
            log("[spider] ${site.name}.$op 调用失败：${cause.javaClass.simpleName}: ${cause.message}")
            null
        } finally {
            executor.shutdownNow()
        }
    }

    private fun ensureSpider(site: VodSite): Spider {
        instances[site.key]?.let { return it }

        val siteGate = siteGates.getOrPut(site.key) { ReentrantLock() }
        siteGate.lock()
        try {
            instances[site.key]?.let { return it }
            val spider = createSpider(site)
            instances[site.key] = spider
            return spider
        } finally {
            siteGate.unlock()
        }
    }

    private fun createSpider(site: VodSite): Spider {
        // 猫源 Node.js bundle：宿主内嵌 Node 运行时提供 /spider/... HTTP JSON 路由
        if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.NODE) {
            val route = site.api.removePrefix("node:")
            log("[spider] ${site.name} 加载 Node 猫源路由：$route")
            return NodeCatSpider(route)
        }
        // Python 脚本源：直接复用 TVBoxOSC python flavor 的 PythonLoader/PythonSpider
        if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.PYTHON) {
            log("[spider] ${site.name} 加载 Python 爬虫：${site.api.take(100)}")
            val app = context as? android.app.Application
                ?: (context.applicationContext as android.app.Application)
            val loader = com.undcover.freedom.pyramid.PythonLoader.getInstance()
                .setApplication(app)
            val spider = loader.getSpider(site.key, site.api, site.ext.orEmpty())
            if (spider is com.github.catvod.crawler.SpiderNull) {
                throw IllegalStateException("Python 爬虫初始化失败：${site.api.take(80)}")
            }
            return spider
        }

        // JS 脚本源：QuickJS 运行时（TVBox JsLoader）
        if (site.spiderKind == com.catclaw.video.data.model.SpiderKind.SCRIPT) {
            val jsApi = jsApiOf(site)
                ?: throw IllegalStateException("该站点没有可用的 JS 脚本地址")
            // csp_ + jar=.js 时 jar 就是脚本本身，不能再当自定义 JS API 的 dex 包加载
            val jsApiJar = site.jar
                ?.takeIf { !it.contains(".js", ignoreCase = true) }
                .orEmpty()
            log("[spider] ${site.name} 加载 JS 爬虫：${jsApi.take(100)}")
            val spider = jsLoader.getSpider(site.key, jsApi, site.ext.orEmpty(), jsApiJar)
            if (spider is com.github.catvod.crawler.SpiderNull) {
                throw IllegalStateException("JS 爬虫初始化失败：${jsApi.take(80)}")
            }
            return spider
        }

        val jarUrl = site.jar?.substringBefore(';')?.takeIf { it.isNotBlank() }
            ?: throw IllegalStateException("该站点没有 spider 包地址（jar 为空）")

        val jarFile = ensureJarFile(jarUrl, site.key)
        val jarPath = jarFile.absolutePath

        // jar 级锁：多站点共用同一 jar 时会写同一个 Init 静态单例
        val jarGate = jarGates.getOrPut(jarPath) { ReentrantLock() }
        jarGate.lock()
        try {
            val loader = loaders.getOrPut(jarPath) { createLoader(jarFile) }
            val className = resolveClassName(site, loader)

            val clazz = loader.loadClass(className)
            // 加固壳的构造函数会读 Init 单例并进 native：状态不对时这里是 SIGABRT 现场，
            // 所以先打一行把「哪个类、壳有没有 native、jar 文件名」留在日志里。
            log("[spider] ${site.name} 实例化 $className（guardNative=${detector.lastJarHasGuardNative}）")
            val spider = clazz.getDeclaredConstructor().newInstance() as Spider

            // 顺序严格对齐 TVBox JarLoader.getSpider：
            //   siteKey → initApi(SpiderApi) → init(Context, ext)
            //
            // 注意：initApi 必须在 init 之前。XBPQ（饭太硬/海阔系）会重写 initApi
            // 并在里面调 super.initApi(api)；顺序反了它拿不到 api 实例。
            spider.siteKey = site.key
            try {
                spider.initApi(SpiderApi())
            } catch (t: Throwable) {
                log("[spider] ${site.name} initApi 抛错（继续）：${t.message}")
            }
            spider.init(context, site.ext ?: "")

            log("[spider] ${site.name} 已实例化：$className")
            return spider
        } finally {
            jarGate.unlock()
        }
    }

    /** 按 `csp_` 剥前缀后逐个候选包名尝试。 */
    private fun resolveClassName(site: VodSite, loader: DexClassLoader): String {
        val raw = site.api.removePrefix("csp_").removePrefix("CSP_")
        val candidates = listOf(
            "com.github.catvod.spider.$raw",
            "com.github.catvod.crawler.$raw",
            raw,
        )
        for (name in candidates) {
            try {
                loader.loadClass(name)
                return name
            } catch (_: ClassNotFoundException) {
                // 继续下一个
            }
        }
        throw ClassNotFoundException("在 jar 中找不到爬虫类：$raw（尝试过 ${candidates.joinToString()}）")
    }

    private fun createLoader(jarFile: File): DexClassLoader {
        log("[spider] 开始为 ${jarFile.name} 创建 DexClassLoader")
        val optDir = File(context.codeCacheDir, "spider_opt").apply { mkdirs() }
        // parent 必须是 App 自身 ClassLoader——宿主提供 Spider/SpiderApi 等桩类
        val loader = DexClassLoader(
            jarFile.absolutePath,
            optDir.absolutePath,
            optDir.absolutePath,
            context.classLoader,
        )

        // ★ 关键：TVBox 在 JarLoader.load() 里对**每个 jar 自带的**
        //   `com.github.catvod.Proxy` 类反射调用 `set(port)`（见 JarLoader.injectProxyPort）。
        //   只写宿主侧的 SpiderApi.hostProxyPort 是不够的 —— jar 内部的 Proxy 端口
        //   仍是 0，于是 playerContent 直接返回「本地代理准备中，请稍后重试」
        //   （实测 csp_Bili / 琉璃 就卡在这里）。
        injectProxyPortToJar(loader)

        // ★ 关键：TVBox 在实例化任何爬虫之前，必须先把 jar 的 Init 类初始化好。
        //   普通包只调 Init.init(Context)；加固包（FishGuard/NP）要走
        //   ProtectedJarDetector 的专用流程（读 DexNative 解出来的真实 DexClassLoader）。
        //   少了这一步，所有 csp_ 站点都会返回 null 或直接崩 —— 这是原版
        //   JarLoader.invokeInit 的核心语义。
        initJar(loader, jarFile)
        return loader
    }

    /**
     * 把本地代理端口注入 jar 自带的 `com.github.catvod.Proxy`（对齐 TVBox
     * `JarLoader.injectProxyPort`）。
     *
     * <p>jar 里的 `Proxy` 是**静态端口持有者**：网盘源拼
     * `http://127.0.0.1:<port>/proxy?do=xxx` 时读它。宿主不注入就恒为 0，
     * 爬虫侧判定「代理未就绪」，playerContent 直接返回一句提示而不干活。</p>
     */
    private fun injectProxyPortToJar(loader: DexClassLoader) {
        val port = LocalProxyServer.currentPort
        if (port <= 0) {
            log("[spider] 注入代理端口时本地代理尚未启动（port=0）")
            return
        }
        // 注意两个不同的类，都要试：
        //   com.github.catvod.spider.Proxy   ← jar 自带的（实测本订阅的 jar 用的是这个）
        //   com.github.catvod.Proxy          ← TVBox 宿主侧的（原版 injectProxyPort 注入它）
        // 只注入后者时，jar 内部的静态端口仍是 0，playerContent 直接回
        // 「本地代理准备中，请稍后重试」（实测 csp_Bili / 琉璃）。
        val candidates = listOf(
            "com.github.catvod.spider.Proxy",
            "com.github.catvod.Proxy",
        )
        var injected = false
        for (name in candidates) {
            try {
                val cls = loader.loadClass(name)
                // set(int) 是最常见的形态；部分版本只有 setPort(int)，都试
                val setter = runCatching { cls.getMethod("set", Int::class.javaPrimitiveType) }
                    .getOrNull()
                    ?: runCatching { cls.getMethod("setPort", Int::class.javaPrimitiveType) }.getOrNull()
                if (setter != null) {
                    setter.invoke(null, port)
                    injected = true
                }
                // 顺带把静态 int 字段也写一遍（有的 jar 只留字段不给 setter）
                for (f in cls.declaredFields) {
                    if (java.lang.reflect.Modifier.isStatic(f.modifiers) &&
                        (f.type == Int::class.javaPrimitiveType || f.type == Integer::class.java)
                    ) {
                        runCatching {
                            f.isAccessible = true
                            f.setInt(null, port)
                        }
                    }
                }
                log("[spider] 已向 jar 的 $name 注入代理端口 $port")
            } catch (_: ClassNotFoundException) {
                // 该 jar 没有这个类，试下一个
            } catch (t: Throwable) {
                log("[spider] 向 $name 注入失败：${t.javaClass.simpleName}: ${t.message}")
            }
        }
        if (!injected) {
            log("[spider] 该 jar 没有可注入的 Proxy 入口（非网盘类站点可忽略）")
        }
    }

    /**
     * 初始化 jar 的 Init 类（对齐 TVBox `JarLoader.invokeInit`）。
     *
     * @throws IllegalStateException 加固包绑定失败时抛出（调用方应放弃该 jar，
     *         绝不能再尝试 newInstance —— 会让 ART abort）
     */
    private fun initJar(loader: DexClassLoader, jarFile: File) {
        val initClass = try {
            loader.loadClass("com.github.catvod.spider.Init")
        } catch (_: ClassNotFoundException) {
            // 没有 Init 类的简单 jar（如纯 JS 包或极简爬虫），跳过
            log("[spider] ${jarFile.name} 无 Init 类，跳过初始化")
            return
        }

        val isProtected = detector.isProtected(jarFile.absolutePath)
        // dex 特征可能漏判；只要 jar 里带 DexNative 就按加固包处理。
        // 漏判的代价是走普通 Init.init() 后 newInstance() 在 native 层 abort（不可捕获）。
        val hasDexNative = detector.hasDexNative(loader)
        log("[spider] ${jarFile.name} 加固判定：isProtected=$isProtected hasDexNative=$hasDexNative")
        if (isProtected || hasDexNative) {
            log("[spider] ${jarFile.name} 是加固包，走 ProtectedInitJar 流程")
            if (!detector.init(initClass)) {
                throw IllegalStateException(
                    "加固 jar 初始化失败（DexNative 未绑定 loader）：${jarFile.name}"
                )
            }
            log("[spider] ${jarFile.name} 加固包初始化成功")
            return
        }

        // 普通包：Init.init(Context)
        try {
            initClass.getMethod("init", android.content.Context::class.java)
                .invoke(null, context)
            log("[spider] ${jarFile.name} 普通包 Init.init 完成")
        } catch (t: Throwable) {
            log("[spider] ${jarFile.name} Init.init 失败（继续）：${t.message}")
        }
    }

    /**
     * 确保 jar 已下载到本地可用文件。
     *
     * <p>三条校验缺一不可：文件存在 + 非空 + 头部是 `PK`（zip）。
     * 原版注释记录过 0 字节缓存直接让 ART abort 的事故。</p>
     */
    private fun ensureJarFile(jarUrl: String, siteKey: String): File {
        val dir = File(context.filesDir, "spider").apply { mkdirs() }
        val name = jarUrl.substringAfterLast('/').substringBefore('?').ifEmpty { "spider.jar" }
        val target = File(dir, "${siteKey.hashCode().toUInt()}_$name")

        if (isUsableJar(target)) return target

        log("[spider] 下载 jar：$jarUrl")
        val resp = Http.getBytes(jarUrl, ua = Http.TVBOX_UA)
        if (!resp.ok || resp.bytes.isEmpty()) {
            throw IllegalStateException("spider 包下载失败（HTTP ${resp.code}）")
        }
        val bytes = stripFakeHeader(resp.bytes)
        if (!isZip(bytes)) {
            throw IllegalStateException("spider 包不是有效 zip（头部 ${bytes.take(4).joinToString(" ") { "%02X".format(it) }}）")
        }

        // 原子写入：先写临时文件再改名，避免半个 jar 被下次当成有效缓存
        val tmp = File(dir, target.name + ".tmp")
        tmp.writeBytes(bytes)
        if (target.exists()) target.delete()
        if (!tmp.renameTo(target)) {
            tmp.copyTo(target, overwrite = true)
            tmp.delete()
        }
        // Android 10+ W^X：可写 dex 会被拒绝加载
        target.setReadOnly()
        log("[spider] jar 就绪：${target.name}（${bytes.size} 字节）")
        return target
    }

    /** 剥掉伪装在 zip 前的图片/文本头（大量 spider 包伪装成 .jpg）。 */
    private fun stripFakeHeader(bytes: ByteArray): ByteArray {
        // 本地 zip 文件头 "PK\x03\x04"
        var i = 0
        while (i + 4 <= bytes.size) {
            if (bytes[i] == 'P'.code.toByte() && bytes[i + 1] == 'K'.code.toByte() &&
                bytes[i + 2] == 0x03.toByte() && bytes[i + 3] == 0x04.toByte()
            ) {
                return if (i == 0) bytes else bytes.copyOfRange(i, bytes.size)
            }
            i++
        }
        return bytes
    }

    private fun isZip(bytes: ByteArray): Boolean =
        bytes.size > 4 &&
            bytes[0] == 'P'.code.toByte() && bytes[1] == 'K'.code.toByte() &&
            bytes[2] == 0x03.toByte() && bytes[3] == 0x04.toByte()

    /** 缓存是否可用：存在 + 非空 + 头部是 PK。只判存在会让 0 字节缓存进 ART。 */
    private fun isUsableJar(f: File): Boolean {
        if (!f.exists() || !f.isFile) return false
        if (f.length() < 4) return false
        return try {
            val head = f.inputStream().use { ins ->
                ByteArray(4).also { buf -> ins.read(buf) }
            }
            head[0] == 'P'.code.toByte() && head[1] == 'K'.code.toByte()
        } catch (_: Throwable) {
            false
        }
    }

    /** 释放某站点的爬虫实例（切换订阅/站点配置变化时用）。 */
    fun release(siteKey: String) {
        instances.remove(siteKey)?.let { spider ->
            // JS 爬虫的缓存与销毁都在 JsLoader 里，避免销毁后又被缓存取回
            if (spider !is com.github.catvod.crawler.js.JsSpider) {
                runCatching { spider.destroy() }
            }
        }
        jsLoader.remove(siteKey)
        siteGates.remove(siteKey)
    }

    fun releaseAll() {
        instances.keys.toList().forEach { release(it) }
        jsLoader.clear()
        loaders.clear()
    }

    /**
     * 对**所有已加载**的 jar 重新注入代理端口。
     *
     * <p>为什么需要：代理服务器与 jar 加载存在启动顺序竞争 —— 若某个 jar 在代理
     * 就绪前就被加载，它拿到的端口是 0。原版 `JarLoader.setRecentJarKey` 每次切站
     * 都会重注入一次，这里提供批量重注入入口。</p>
     */
    fun reinjectProxyPort() {
        val port = LocalProxyServer.currentPort
        if (port <= 0) {
            log("[spider] 重注入跳过：本地代理未启动")
            return
        }
        com.github.catvod.crawler.SpiderApi.setHostProxyPort(port)
        for ((path, loader) in loaders) {
            try {
                for (name in listOf("com.github.catvod.spider.Proxy", "com.github.catvod.Proxy")) {
                    val cls = try {
                        loader.loadClass(name)
                    } catch (_: ClassNotFoundException) {
                        continue
                    }
                    runCatching {
                        cls.getMethod("set", Int::class.javaPrimitiveType).invoke(null, port)
                    }
                    for (f in cls.declaredFields) {
                        if (java.lang.reflect.Modifier.isStatic(f.modifiers) &&
                            f.type == Int::class.javaPrimitiveType
                        ) {
                            runCatching { f.isAccessible = true; f.setInt(null, port) }
                        }
                    }
                }
            } catch (t: Throwable) {
                log("[spider] ${path.substringAfterLast('/')} 重注入失败：${t.message}")
            }
        }
        log("[spider] 已对 ${loaders.size} 个 jar 重注入代理端口 $port")
    }

    // ── 代理回调（对齐 TVBox JarLoader.proxyInvoke） ──────────────

    /**
     * 把 `/proxy` 请求转给 jar 的 `proxy(Map)` 静态方法。
     *
     * <p>查找顺序对齐原版：先按 `siteKey` 找对应 jar，再试最近使用的，
     * 最后遍历所有已加载 jar —— 因为站点 jar 常共用同一个 Proxy 实现。</p>
     */
    fun proxyInvoke(params: Map<String, String>): Array<Any?>? {
        // ① 按 siteKey 定位
        val siteKey = params["siteKey"]
        if (!siteKey.isNullOrEmpty()) {
            instances[siteKey]?.let { spider ->
                invokeProxy(spider.javaClass.classLoader, params)?.let { return it }
            }
        }
        // ② 遍历所有已加载的 loader
        for ((_, loader) in loaders) {
            invokeProxy(loader, params)?.let { return it }
        }
        return null
    }

    /** 反射调 `com.github.catvod.spider.Proxy.proxy(Map)`。 */
    private fun invokeProxy(loader: ClassLoader?, params: Map<String, String>): Array<Any?>? {
        if (loader == null) return null
        return try {
            val clazz = loader.loadClass("com.github.catvod.spider.Proxy")
            val result = clazz.getMethod("proxy", Map::class.java).invoke(null, params)
            @Suppress("UNCHECKED_CAST")
            result as? Array<Any?>
        } catch (_: ClassNotFoundException) {
            null
        } catch (t: Throwable) {
            log("[proxy] Proxy.proxy 调用失败：${t.javaClass.simpleName}: ${t.message}")
            null
        }
    }

    companion object {
        private const val TAG = "CatClawSpider"

        var logger: ((String) -> Unit)? = null

        /**
         * 诊断日志：同时进 logcat 与可选出口。
         *
         * <p>之前只走 `logger`，而生产路径没人设置它 ⇒ 真机排障时一条 `[spider]`
         * 都看不到（0.3.1 的教训：没有日志只能靠猜）。现在固定打 logcat，
         * 用 `adb logcat -s CatClawSpider` 就能看到。</p>
         */
        private fun log(msg: String) {
            android.util.Log.i(TAG, msg)
            logger?.invoke(msg)
        }

        /**
         * 单次协议调用超时（秒）。TVBox 用站点自己的 `playTimeoutSeconds`，
         * 这里取订阅 `timeout` 或此默认值。没有超时保护的后果见 [call] 注释。
         */
        private const val DEFAULT_CALL_TIMEOUT_SEC = 20

        /**
         * 把本地代理端口注入爬虫侧（对齐 TVBox `JarLoader.injectProxyPort`）。
         *
         * <p>两处都要写：宿主自己的 `com.github.catvod.Proxy`（若存在），
         * 以及每个 jar 里自带的 `com.github.catvod.Proxy`（jar 自带时以 jar 为准）。</p>
         */
        fun injectProxyPort(port: Int) {
            SpiderApi.setHostProxyPort(port)
            try {
                val hostProxy = Class.forName("com.github.catvod.Proxy")
                hostProxy.getMethod("set", Int::class.javaPrimitiveType).invoke(null, port)
            } catch (_: Throwable) {
            }
        }
    }
}
