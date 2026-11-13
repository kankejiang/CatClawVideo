package com.catclaw.video.data.provider

import android.content.Context
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import kotlinx.coroutines.Dispatchers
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
     * 原版同样把「同名命中」放在前面，这里保持。
     */
    suspend fun searchAll(
        sites: List<VodSite>,
        keyword: String,
        limitPerSite: Int = 20,
    ): List<VodItem> = withContext(Dispatchers.IO) {
        val usable = sites.filter { it.playable && it.declaredSearch }
        if (usable.isEmpty()) return@withContext emptyList()
        val results = mutableListOf<VodItem>()
        // 并发但限流，避免一次打几十个站点被判定为攻击
        val chunks = usable.chunked(6)
        for (chunk in chunks) {
            val part = chunk.map { site ->
                runCatching { search(site, keyword).take(limitPerSite) }.getOrDefault(emptyList())
            }
            part.forEach { results.addAll(it) }
        }
        // 标题完全一致的排前面（用户搜「片名」时最可能是要这个）
        val kw = keyword.trim()
        results.sortedByDescending { it.title.trim() == kw }
    }

    suspend fun getPlaySources(site: VodSite, item: VodItem): List<VodPlaySource> =
        withContext(Dispatchers.IO) {
            when {
                spider.canHandle(site) -> spider.getPlaySources(site, item)
                macCms.canHandle(site) -> macCms.getPlaySources(site, item)
                else -> emptyList()
            }
        }

    suspend fun resolvePlayUrl(site: VodSite, item: VodItem, episode: VodEpisode): PlayRequest =
        withContext(Dispatchers.IO) {
            when {
                spider.canHandle(site) -> spider.resolvePlayUrl(site, item, episode)
                else -> macCms.resolvePlayUrl(site, episode)
            }
        }

    /** 站点是否走爬虫运行时（UI 上用于标注）。 */
    fun isSpiderSite(site: VodSite): Boolean =
        site.spiderKind == SpiderKind.JAR && spider.canHandle(site)

    companion object {
        var logger: ((String) -> Unit)? = null
    }
}
