package com.catclaw.video.data.subscription

import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodSite
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser

/**
 * TVBox / 影视仓订阅解析器（移植自 MAUI 版 `TvBoxSubscriptionManager`）。
 *
 * <p>负责把明文配置 JSON 变成统一的 [VodSite] 列表，并做两件原版关键的事：</p>
 * 1. **多仓展开**：顶层只有 `urls` 没有 `sites` 时，是「影视仓多仓」索引，
 *    要先挑一条线，再拿那条线的地址去取真配置。原版曾有 bug——只按 `sites` 解析，
 *    表现是「订阅添加成功但首页是空的」。
 * 2. **相对路径解析**：站点 jar 常写作 `./libs/x.jar`，相对订阅源目录；
 *    `./` 和 `../` 都要认（只认 `./` 会让上一级目录的 jar 直接 404）。
 */
object TvBoxConfigParser {

    /** 仓库套仓库到第几层就判定为配置错误（防 urls 互相指向造成无限递归）。 */
    private const val MAX_REPO_DEPTH = 3

    /** 多仓里的一条线路（影视仓 `urls[]` 的 name/url）。 */
    data class SubscriptionLine(val name: String, val url: String)

    sealed class LoadResult {
        /** 解出站点列表。 */
        data class Sites(
            val sites: List<VodSite>,
            /** 订阅顶层 `flags`：VIP 解析器标识列表（TVBox `ApiConfig.vipParseFlags`），
             *  爬虫 `playerContent` 的第三参就是它。 */
            val vipFlags: List<String> = emptyList(),
            /** 订阅顶层 `spider` 全局包地址。 */
            val globalSpider: String? = null,
            /** 订阅顶层 `danmaku`：弹幕搜索接口模板（含 {name}/{episode} 占位符）。 */
            val danmakuUrl: String? = null,
        ) : LoadResult()
        /** 是多仓索引：需要先选一条线，再递归加载那条线。 */
        data class Lines(val lines: List<SubscriptionLine>, val resolvedFrom: String) : LoadResult()
        data class Fail(val message: String) : LoadResult()
    }

    /**
     * 解析配置文本。
     *
     * @param text 明文配置
     * @param subscriptionName 订阅显示名（一般是 host）
     * @param baseUrl 订阅地址的目录部分，用于解析 `./` / `../` 相对 jar
     * @param depth 当前递归深度
     * @param lineIndex `#line=N` 选中的线路（从 0 开始）
     */
    fun parse(
        text: String,
        subscriptionName: String,
        baseUrl: String,
        depth: Int = 0,
        lineIndex: Int = 0,
    ): LoadResult {
        val root = try {
            JsonParser.parseString(text)
        } catch (e: Throwable) {
            return LoadResult.Fail("配置不是合法 JSON：${e.message}")
        }
        if (!root.isJsonObject) {
            return LoadResult.Fail("配置顶层不是 JSON 对象")
        }
        val obj = root.asJsonObject

        // 多仓索引：顶层只有 urls、没有 sites
        val lines = readLines(obj)
        if (lines.isNotEmpty()) {
            if (depth >= MAX_REPO_DEPTH) {
                return LoadResult.Fail("多仓订阅嵌套超过 $MAX_REPO_DEPTH 层，判定为配置错误。")
            }
            val pick = lines[lineIndex.coerceIn(0, lines.lastIndex)]
            return LoadResult.Lines(lines, resolveRepoUrl(pick.url, baseUrl))
        }

        val sites = readSites(obj, subscriptionName, baseUrl)
        if (sites.isEmpty()) {
            // 用户常直接把 MacCMS 的 api.php 地址当订阅贴进来（TVBox 生态里很常见）。
            // 原版这里返回空表，表现是「订阅添加成功但首页是空的」——改成自动识别成单站点。
            detectSingleMacCmsSite(obj, baseUrl)?.let { return LoadResult.Sites(listOf(it)) }
            return LoadResult.Fail("配置里没有可用的站点（sites 为空）")
        }
        return LoadResult.Sites(
            sites = sites,
            vipFlags = readStringList(obj, "flags"),
            globalSpider = obj.str("spider").takeIf { it.isNotEmpty() },
            // 弹幕模板：TVBox 的 ApiConfig.danmaku，形如
            // http://host/danmu?name={name}&episode={episode}
            danmakuUrl = obj.str("danmaku").takeIf { it.isNotEmpty() },
        )
    }

    /** 读顶层字符串数组字段（如 `flags`）。 */
    private fun readStringList(obj: JsonObject, key: String): List<String> {
        val el = obj.get(key) ?: return emptyList()
        if (!el.isJsonArray) return emptyList()
        return el.asJsonArray.mapNotNull { item ->
            if (item.isJsonPrimitive) item.asString.takeIf { it.isNotBlank() } else null
        }
    }

    /**
     * 识别「裸 MacCMS 接口响应」并合成一个站点。
     *
     * <p>判据：顶层有 `class` 数组（MacCMS 分类响应）或 `code`+`list`（列表响应），
     * 且没有 `sites`。这样用户把 `.../api.php/provide/vod/` 直接当订阅贴进来也能用。</p>
     */
    private fun detectSingleMacCmsSite(obj: JsonObject, baseUrl: String): VodSite? {
        val hasClass = obj.get("class")?.let { it.isJsonArray } == true
        val hasList = obj.get("list")?.let { it.isJsonArray } == true
        if (!hasClass && !hasList) return null

        // 从基础地址还原 api 根（订阅地址本身就是 api）
        val api = baseUrl.ifEmpty { return null }
        val host = runCatching { java.net.URI(api).host ?: api }.getOrDefault(api)
        return VodSite(
            key = "maccms#${host.hashCode().toUInt()}",
            name = host.ifEmpty { "MacCMS 源" },
            api = api,
            type = 1,
            subscriptionName = host,
            declaredSearch = true,
        )
    }

    /** 只读顶层 `urls` 做线路探测。 */
    fun probeLines(text: String): List<SubscriptionLine> {
        return try {
            val root = JsonParser.parseString(text)
            if (root.isJsonObject) readLines(root.asJsonObject) else emptyList()
        } catch (_: Throwable) {
            emptyList()
        }
    }

    private fun readLines(obj: JsonObject): List<SubscriptionLine> {
        val urls = obj.get("urls") ?: return emptyList()
        if (!urls.isJsonArray) return emptyList()
        val out = mutableListOf<SubscriptionLine>()
        for (el in urls.asJsonArray) {
            if (!el.isJsonObject) continue
            val o = el.asJsonObject
            val name = o.str("name")
            val url = o.str("url")
            if (url.isNotEmpty()) out.add(SubscriptionLine(name.ifEmpty { "线路${out.size + 1}" }, url))
        }
        return out
    }

    private fun readSites(
        obj: JsonObject,
        subscriptionName: String,
        baseUrl: String,
    ): List<VodSite> {
        // 订阅级全局 spider：站点没自带 jar 时回退到它
        val globalSpider = obj.str("spider").takeIf { it.isNotEmpty() }
        val siteArr = obj.get("sites") ?: return emptyList()
        if (!siteArr.isJsonArray) return emptyList()

        val out = mutableListOf<VodSite>()
        for (el in siteArr.asJsonArray) {
            if (!el.isJsonObject) continue
            val s = el.asJsonObject
            val key = s.str("key")
            val name = s.str("name")
            val api = s.str("api")
            val type = s.intOrNull("type") ?: -1
            if (key.isEmpty() || name.isEmpty()) continue

            // ext 可能是字符串（URL/密文），也可能是内嵌对象/数组（如小雅 Alist 的全局配置）
            val ext: String? = s.get("ext")?.takeIf { !it.isJsonNull }?.let {
                if (it.isJsonPrimitive) it.asString else it.toString()
            }
            val ownJar = s.get("jar")?.takeIf { it.isJsonPrimitive }?.asString
            val jar = ownJar?.takeIf { it.isNotBlank() } ?: globalSpider
            val timeout = s.intOrNull("timeout")

            val spiderKind = classifySpiderKind(type, api, jar)
            // 「可用」= 宿主当前有对应实现：
            //   · MacCMS（type 0/1 + http）走内置 HTTP 适配器（JSON/XML 双协议）
            //   · csp_ + 有 jar 包 走 DexClassLoader 运行时
            // JS 脚本源与缺包的 jar 才是真的不可用 —— 它们只解析出来占位，
            // 不进首页站点列表、不参与搜索（否则用户点进去必然空列表）。
            val jarPath = jar?.substringBefore(';')?.trim()
            val supported = when {
                spiderKind == SpiderKind.NONE &&
                    (type == 0 || type == 1) &&
                    api.startsWith("http", ignoreCase = true) -> true

                spiderKind == SpiderKind.JAR &&
                    api.startsWith("csp_", ignoreCase = true) &&
                    !jarPath.isNullOrEmpty() -> true

                else -> false
            }
            // TVBox 的约定是「默认都参与搜索，站点可用 searchable=0 关掉」，
            // 这里保持一致；脚本源无论如何都不参与。
            val searchable = if (!supported) false else readFlag(s, "searchable") ?: true

            out.add(
                VodSite(
                    key = key,
                    name = name,
                    api = fixRelative(api, baseUrl) ?: api,
                    type = type,
                    ext = fixRelative(ext, baseUrl),
                    subscriptionName = subscriptionName,
                    jar = fixRelative(jar, baseUrl),
                    spiderKind = spiderKind,
                    timeoutSeconds = timeout,
                    declaredSearch = searchable,
                    statusNote = if (supported) null else unsupportedNote(type, api, spiderKind, jarPath),
                )
            )
        }
        return out
    }

    /**
     * 判定爬虫运行时类型。type=3 按 api 形态细分：`csp_` 前缀为爬虫
     * （jar 或 JS，取决于 spider 包扩展名）、http(s) 地址为脚本爬虫。
     */
    private fun classifySpiderKind(type: Int, api: String, spiderPkg: String?): SpiderKind {
        if (type != 3) return SpiderKind.NONE
        if (api.startsWith("csp_", ignoreCase = true)) {
            // spider 包是 .js 文件时 csp_ 站点走 JS 引擎而非 dex
            // （格式 "url;md5;hash"，取 URL 段并剥掉 ?query 再判扩展名）
            val pkgPath = spiderPkg?.substringBefore(';')?.substringBefore('?')
            if (!pkgPath.isNullOrEmpty() &&
                (pkgPath.endsWith(".js", ignoreCase = true) || pkgPath.endsWith(".drpy", ignoreCase = true))
            ) {
                return SpiderKind.SCRIPT
            }
            return SpiderKind.JAR
        }
        if (api.startsWith("http", ignoreCase = true)) return SpiderKind.SCRIPT
        return SpiderKind.JAR
    }

    /** 不可用原因：只说明「宿主缺什么」，不再把「需要运行时但已经具备」误标成不可播。 */
    private fun unsupportedNote(
        type: Int,
        api: String,
        kind: SpiderKind,
        jarPath: String?,
    ): String = when {
        kind == SpiderKind.SCRIPT -> "JS 脚本源 · 需 JS 引擎（本版未接入）"
        kind == SpiderKind.JAR && api.startsWith("csp_", ignoreCase = true) && jarPath.isNullOrEmpty() ->
            "缺少 spider 包地址（订阅未声明 jar/spider）"
        type == 3 -> "爬虫源类型不识别：${api.take(48)}"
        type == 0 || type == 1 -> "接口地址不可用：${api.take(48)}"
        else -> "type $type · 暂不支持"
    }

    /**
     * 解析 `./` 与 `../` 相对路径。原版只认 `./` 时，上一级目录的 jar 会直接 404。
     */
    fun fixRelative(value: String?, baseUrl: String): String? {
        if (value.isNullOrBlank()) return value
        val v = value.trim()
        if (baseUrl.isEmpty()) return v
        // 绝对地址、内嵌 JSON、协议前缀一律不动
        if (v.startsWith("http", ignoreCase = true) ||
            v.startsWith("json:", ignoreCase = true) ||
            v.startsWith("{") || v.startsWith("[") ||
            v.startsWith("clan:", ignoreCase = true) ||
            v.startsWith("file:", ignoreCase = true)
        ) {
            return v
        }
        if (!v.startsWith("./") && !v.startsWith("../")) return v
        return try {
            java.net.URI(baseUrl).resolve(v).toString()
        } catch (_: Throwable) {
            v
        }
    }

    /** 多仓线路地址可能是相对订阅地址的相对路径。 */
    private fun resolveRepoUrl(lineUrl: String, baseUrl: String): String {
        if (lineUrl.startsWith("http", ignoreCase = true)) return lineUrl
        return fixRelative(lineUrl, baseUrl) ?: lineUrl
    }

    // ── JSON 小工具 ─────────────────────────────────────────────

    private fun JsonObject.str(key: String): String {
        val el: JsonElement = get(key) ?: return ""
        return if (el.isJsonPrimitive) el.asString else ""
    }

    private fun JsonObject.intOrNull(key: String): Int? {
        val el = get(key) ?: return null
        if (!el.isJsonPrimitive) return null
        return runCatching { el.asInt }.getOrNull()
    }

    /** 源里 searchable/quickSearch 常写作 1/0 而非 true/false。 */
    fun readFlag(obj: JsonObject, key: String): Boolean? {
        val el = obj.get(key) ?: return null
        if (!el.isJsonPrimitive) return null
        val p = el.asJsonPrimitive
        return when {
            p.isBoolean -> p.asBoolean
            p.isNumber -> p.asInt != 0
            p.isString -> when (p.asString.lowercase()) {
                "true", "1" -> true
                "false", "0" -> false
                else -> null
            }
            else -> null
        }
    }
}
