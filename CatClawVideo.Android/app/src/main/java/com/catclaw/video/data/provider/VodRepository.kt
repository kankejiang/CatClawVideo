package com.catclaw.video.data.provider

import android.content.Context
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodDetail
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext

/**
 * 片源统一入口（对应 MAUI 版 `CompositeVodSourceProvider`）。
 *
 * <p>按站点类型路由到具体实现：</p>
 * <ul>
 *   <li>`type = 0/1` 或 api 含 `api.php/provide/vod` → [MacCmsProvider]</li>
 *   <li>`type = 3` 且 api 为 `csp_Xxx` → [SpiderJarRuntime]（DexClassLoader 加载 jar）</li>
 *   <li>`type = 3` 且 api 为 http 脚本 → 本版本暂未接入 JS 引擎，明确报不可用</li>
 * </ul>
 *
 * <p>所有方法都切到 [Dispatchers.IO]：解析在几百 KB 的 JSON 上不该占主线程
 * （原版专门加了 `ConfigureAwait(false)` 说明这一点）。</p>
 */
class VodRepository(context: Context) {

    private val appContext = context.applicationContext
    private val macCms = MacCmsProvider()

    /** spider jar 运行时（对外暴露，供本地代理服务器回调）。 */
    val spiderRuntime = SpiderJarRuntime(appContext)
    private val spider: SpiderJarRuntime get() = spiderRuntime

    init {
        // 日志出口：排查「某站点为什么起不来」时看这个
        SpiderJarRuntime.logger = { msg -> logger?.invoke(msg) }
        MacCmsProvider.logger = { msg -> logger?.invoke(msg) }
        PlayUrlSniffer.logger = { msg -> logger?.invoke(msg) }
    }

    /** 站点能否取数（不可播的给出原因，UI 直接展示）。 */
    fun availabilityNote(site: VodSite): String? {
        if (!site.playable) return site.statusNote
        return when {
            spider.canHandle(site) && !spider.isReady() -> "jar 爬虫运行时尚未就绪"
            else -> null
        }
    }

    suspend fun getCategories(site: VodSite): List<VodCategory> = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.getCategories(site)
            macCms.canHandle(site) -> macCms.getCategories(site)
            else -> emptyList()
        }
    }

    /**
     * 首页推荐内容。「分类为空但首页 list 有数据」的站点靠它出内容
     * （实测 FishCloud：class 为空、list 有 50KB）。
     */
    suspend fun getHomeRecommend(site: VodSite): List<VodItem> = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.getHomeRecommend(site)
            else -> emptyList()
        }
    }

    /**
     * 首页轮播/推荐位（`homeVideoContent`）。
     */
    suspend fun getHomeBanner(site: VodSite): List<VodItem> = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.getHomeBanner(site)
            else -> emptyList()
        }
    }

    suspend fun getItems(
        site: VodSite,
        category: VodCategory,
        page: Int = 1,
        filter: Map<String, String> = emptyMap(),
    ): List<VodItem> = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.getItems(site, category, page, filter)
            macCms.canHandle(site) -> macCms.getItems(site, category, page, filter)
            else -> emptyList()
        }
    }

    suspend fun search(site: VodSite, keyword: String): List<VodItem> = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.search(site, keyword)
            macCms.canHandle(site) -> macCms.search(site, keyword)
            else -> emptyList()
        }
    }

    /**
     * 跨源聚合搜索：并发打所有可搜站点，按标题相似度粗排。
     *
     * <p>原来写作 `chunk.map { search(...) }`，看着是分批并发、实际是顺序执行：
     * 一个卡住的 jar 站点（默认 20s 超时）会把整次搜索拖到几分钟。现在用
     * [Semaphore] 限流并发，并通过 [onPartial] 把每个站点的结果**边搜边回调**，
     * 用户不必等全部站点结束才看到内容。</p>
     *
     * @param concurrency 同时在跑的站点数（默认 5：够快，又不至于被判定成扫描）
     * @param onPartial 单个站点出结果时回调（在 IO 线程，UI 侧需自行切主线程）
     */
    suspend fun searchAll(
        sites: List<VodSite>,
        keyword: String,
        limitPerSite: Int = 20,
        concurrency: Int = 5,
        onSiteDone: (suspend (VodSite, List<VodItem>) -> Unit)? = null,
        onPartial: (suspend (List<VodItem>) -> Unit)? = null,
    ): List<VodItem> = withContext(Dispatchers.IO) {
        val kw = keyword.trim()
        if (kw.isEmpty()) return@withContext emptyList()
        val usable = sites.filter { it.playable && it.declaredSearch }
        if (usable.isEmpty()) return@withContext emptyList()

        val gate = Semaphore(concurrency.coerceAtLeast(1))
        val collected = java.util.Collections.synchronizedList(mutableListOf<VodItem>())
        coroutineScope {
            usable.map { site ->
                async {
                    gate.withPermit {
                        val part = runCatching { search(site, kw).take(limitPerSite) }
                            .getOrDefault(emptyList())
                        if (part.isNotEmpty()) {
                            collected.addAll(part)
                            onPartial?.invoke(part)
                        }
                        onSiteDone?.invoke(site, part)
                        part
                    }
                }
            }.awaitAll()
        }
        // 标题完全一致的排前面（用户搜「片名」时最可能是要这个）
        collected.toList().sortedByDescending { it.title.trim() == kw }
    }

    /**
     * 执行操作入口卡（扫码登录、网盘配置等）。
     *
     * @return 爬虫返回的原始串；null 表示该站点不支持 action 或调用失败。
     */
    suspend fun runAction(site: VodSite, item: VodItem): String? = withContext(Dispatchers.IO) {
        if (item.action.isBlank()) return@withContext null
        when {
            spider.canHandle(site) -> spider.action(site, item.action)
            else -> null
        }
    }

    suspend fun getDetail(site: VodSite, item: VodItem): VodDetail = withContext(Dispatchers.IO) {
        when {
            spider.canHandle(site) -> spider.getDetail(site, item)
            macCms.canHandle(site) -> macCms.getDetail(site, item)
            else -> VodDetail()
        }
    }

    suspend fun getPlaySources(site: VodSite, item: VodItem): List<VodPlaySource> =
        getDetail(site, item).sources

    suspend fun resolvePlayUrl(site: VodSite, item: VodItem, episode: VodEpisode): PlayRequest =
        withContext(Dispatchers.IO) {
            when {
                spider.canHandle(site) -> spider.resolvePlayUrl(site, item, episode)
                else -> macCms.resolvePlayUrl(site, episode)
            }
        }

    /** 站点是否走爬虫运行时（UI 上用于标注）。 */
    fun isSpiderSite(site: VodSite): Boolean =
        site.spiderKind != SpiderKind.NONE && spider.canHandle(site)

    companion object {
        var logger: ((String) -> Unit)? = null
    }
}
