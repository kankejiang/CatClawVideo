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
                // 先打印第一条的原始 detailContent 返回，定位解析问题
                runCatching {
                    val raw = rt.callRaw(site, "detailContent") { sp ->
                        sp.detailContent(listOf(items[0].id))
                    }
                    log("[3/4] 原始 detailContent（前 600 字）：")
                    log("       ${raw?.take(600)}")
                }.onFailure { log("       原始调用失败：${it.message}") }

                // 逐条尝试，优先找「非搜索线」且有剧集的条目
                // （PianDan 这类聚合站的首页列表常带一条 flag 内嵌 bucket 的「搜索」线，
                //   那条线没有播放地址，是正常的，不该拿它判失败）
                var picked: Pair<VodItem, List<com.catclaw.video.data.model.VodPlaySource>>? = null
                for (cand in items.take(8)) {
                    val srcs = runCatching { rt.getPlaySources(site, cand) }.getOrDefault(emptyList())
                    if (srcs.isEmpty()) continue
                    val playable = srcs.filter { s -> s.episodes.any { it.url.startsWith("http") } }
                    log("       《${cand.title}》线路：${srcs.joinToString { s -> "${s.name}(${s.episodes.size}集)" }}")
                    if (playable.isNotEmpty()) {
                        picked = cand to playable
                        break
                    }
                }
                if (picked == null) {
                    log("[3/4] 前 8 条都没有可播线路")
                    return@Thread
                }
                log("[3/4] 详情 OK：《${picked.first.title}》${picked.second.size} 条可播线路")

                log("[4/4] 取播放地址…")
                val firstSource = picked.second.first()
                val ep = firstSource.episodes.firstOrNull { it.url.startsWith("http") }
                if (ep == null) {
                    log("[4/4] 无可播剧集")
                    return@Thread
                }
                log("       线路=${firstSource.name} 集=${ep.name}")
                val play = rt.resolvePlayUrl(site, picked.first, ep)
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
