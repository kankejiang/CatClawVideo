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

                // ③ 分类
                val mac = MacCmsProvider()
                val cats = mac.getCategories(site)
                log("[3/6] 分类 OK：${cats.size} 个 -> ${cats.take(6).joinToString { it.name }}")
                if (cats.isEmpty()) return@Thread

                // ④ 列表
                val items: List<VodItem> = mac.getItems(site, cats.first(), 1)
                log("[4/6] 列表 OK：${items.size} 条 -> ${items.take(3).joinToString { it.title }}")
                if (items.isEmpty()) return@Thread

                // ⑤ 详情
                val sources = items.asSequence()
                    .take(3)
                    .mapNotNull { it to mac.getPlaySources(site, it) }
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
                val play = mac.resolvePlayUrl(site, ep)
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
