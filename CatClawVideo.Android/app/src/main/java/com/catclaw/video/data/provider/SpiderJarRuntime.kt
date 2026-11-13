package com.catclaw.video.data.provider

import android.content.Context
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodCategory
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

    /** 已加载的爬虫实例，key = 站点 key。 */
    private val instances = ConcurrentHashMap<String, Spider>()

    /** 站点级初始化锁（同一个站点不并发 init）。 */
    private val siteGates = ConcurrentHashMap<String, ReentrantLock>()

    /** jar 级初始化锁（同一个 jar 文件不并发 init——共用静态单例）。 */
    private val jarGates = ConcurrentHashMap<String, ReentrantLock>()

    /** 已就绪的 jar 路径（key = jar 绝对路径，value = DexClassLoader）。 */
    private val loaders = ConcurrentHashMap<String, DexClassLoader>()

    fun canHandle(site: VodSite): Boolean =
        site.type == 3 && site.api.startsWith("csp_", ignoreCase = true)

    fun isReady(): Boolean = true

    // ── 对外 API ────────────────────────────────────────────────

    fun getCategories(site: VodSite): List<VodCategory> {
        val json = call(site, "homeContent") { spider ->
            spider.homeContent(false)
        } ?: return emptyList()
        return SpiderJsonParser.parseCategories(json)
    }

    fun getItems(
        site: VodSite,
        category: VodCategory,
        page: Int,
        filter: Map<String, String>,
    ): List<VodItem> {
        val json = call(site, "categoryContent") { spider ->
            val ext = if (filter.isEmpty()) null else HashMap(filter)
            spider.categoryContent(category.id, page.toString(), filter.isNotEmpty(), ext)
        } ?: return emptyList()
        return SpiderJsonParser.parseItems(json, site.key, site.name)
    }

    fun search(site: VodSite, keyword: String): List<VodItem> {
        val json = call(site, "searchContent") { spider ->
            // 协议第三参是页码；原版曾把 page 传成 false 导致翻页失效
            spider.searchContent(keyword, true, "1")
        } ?: return emptyList()
        return SpiderJsonParser.parseItems(json, site.key, site.name)
    }

    fun getPlaySources(site: VodSite, item: VodItem): List<VodPlaySource> {
        val json = call(site, "detailContent") { spider ->
            // detailContent 收的是 List<String>，必须传真正的列表而不是把 id 包成字符串
            spider.detailContent(listOf(item.id))
        } ?: return emptyList()
        return SpiderJsonParser.parsePlaySources(json)
    }

    fun resolvePlayUrl(site: VodSite, item: VodItem, episode: VodEpisode): PlayRequest {
        val flag = episode.flag ?: ""
        val json = call(site, "playerContent") { spider ->
            // 第三参 vipFlags 传空列表（不是 null，个别 jar 会直接遍历）
            spider.playerContent(flag, episode.url, emptyList())
        }
        if (json.isNullOrBlank()) {
            throw IllegalStateException("爬虫没有返回播放地址（playerContent 为空）")
        }
        return SpiderJsonParser.parsePlayRequest(json, episode.name)
    }

    // ── 调用骨架 ────────────────────────────────────────────────

    /**
     * 取（必要时初始化）站点爬虫实例，执行 [block]。
     *
     * <p>任何异常都收敛成 null 并记日志——原版的教训是：捕获 Throwable 后
     * **绝不能再尝试 newInstance**，Guard 壳在初始化失败后会 abort。</p>
     */
    private fun <T> call(site: VodSite, op: String, block: (Spider) -> T?): T? {
        val spider = try {
            ensureSpider(site)
        } catch (t: Throwable) {
            log("[spider] ${site.name} 初始化失败：${t.javaClass.simpleName}: ${t.message}")
            return null
        }
        return try {
            block(spider)
        } catch (t: Throwable) {
            log("[spider] ${site.name}.$op 调用失败：${t.javaClass.simpleName}: ${t.message}")
            null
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
            val spider = clazz.getDeclaredConstructor().newInstance() as Spider

            // 顺序固定：siteKey → initApi → init(Context, ext)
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
        val optDir = File(context.codeCacheDir, "spider_opt").apply { mkdirs() }
        // parent 必须是 App 自身 ClassLoader——宿主提供 Spider/SpiderApi 等桩类
        return DexClassLoader(
            jarFile.absolutePath,
            optDir.absolutePath,
            null,
            context.classLoader,
        )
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
        instances.remove(siteKey)?.let { runCatching { it.destroy() } }
        siteGates.remove(siteKey)
    }

    fun releaseAll() {
        instances.keys.toList().forEach { release(it) }
        loaders.clear()
    }

    companion object {
        var logger: ((String) -> Unit)? = null
        private fun log(msg: String) = logger?.invoke(msg)
    }
}
