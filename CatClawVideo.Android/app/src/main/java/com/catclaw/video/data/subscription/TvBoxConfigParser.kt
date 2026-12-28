package com.catclaw.video.data.subscription

import com.catclaw.video.data.model.ParseRule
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
            /** 订阅顶层 `lives`：直播源地址（M3U / TVBox 直播 txt），自动同步到直播页。 */
            val liveUrls: List<String> = emptyList(),
            /** 直播 EPG 模板：支持 `{name}` / `{date}` 占位符，或直接是 XMLTV 地址。 */
            val epgUrls: List<String> = emptyList(),
            /** 首页壁纸（直接图片地址）。 */
            val wallpaper: String? = null,
            /** 订阅顶层 `parses` / `parse`：解析接口规则（TVBox SuperParse）。 */
            val parseRules: List<ParseRule> = emptyList(),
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
            liveUrls = readLiveUrls(obj, baseUrl),
            epgUrls = readEpgUrls(obj, baseUrl),
            wallpaper = obj.str("wallpaper")
                .takeIf { it.isNotBlank() }
                ?.let { fixRelative(it, baseUrl) ?: it },
            parseRules = readParseRules(obj, baseUrl),
        )
    }

    /**
     * 读取订阅里的直播源地址。
     *
     * <p>TVBox 的 `lives` 有两种常见写法：对象数组
     * `[{"name":"x","url":"http://...","type":0}]`，或直接一个字符串地址。
     * 相对路径按订阅目录解析；只收 http(s)，并把去重后的顺序保留下来。</p>
     */
    private fun readLiveUrls(obj: JsonObject, baseUrl: String): List<String> {
        val el = obj.get("lives") ?: obj.get("live") ?: return emptyList()
        val out = mutableListOf<String>()

        fun add(raw: String) {
            val value = raw.trim()
            if (value.isEmpty()) return
            val fixed = fixRelative(value, baseUrl) ?: value
            if (fixed.startsWith("http", ignoreCase = true) && fixed !in out) out.add(fixed)
        }

        when {
            el.isJsonArray -> el.asJsonArray.forEach { item ->
                when {
                    item.isJsonPrimitive -> add(item.asString)
                    item.isJsonObject -> {
                        val o = item.asJsonObject
                        val url = o.str("url").ifEmpty { o.str("api") }
                        if (url.isNotEmpty()) add(url)
                    }
                }
            }
            el.isJsonPrimitive -> add(el.asString)
        }
        return out
    }

    /**
     * 读取 EPG 模板。
     *
     * <p>TVBox 两种常见写法：顶层 `"epg": "http://…/{name}/{date}"`，
     * 或直播源对象里 `{"name":"直播","url":"…","epg":"…"}`。
     * 支持字符串、数组和 `#` 分隔的多地址。</p>
     */
    private fun readEpgUrls(obj: JsonObject, baseUrl: String): List<String> {
        val out = mutableListOf<String>()

        fun add(raw: String) {
            raw.split('#').forEach { part ->
                val value = part.trim()
                if (value.isEmpty()) return@forEach
                val fixed = fixRelative(value, baseUrl) ?: value
                if (fixed !in out) out.add(fixed)
            }
        }

        fun read(el: JsonElement?) {
            when {
                el == null -> Unit
                el.isJsonPrimitive -> add(el.asString)
                el.isJsonArray -> el.asJsonArray.forEach { read(it) }
                el.isJsonObject -> add(el.asJsonObject.str("epg"))
            }
        }

        read(obj.get("epg"))
        val lives = obj.get("lives") ?: obj.get("live")
        if (lives?.isJsonArray == true) lives.asJsonArray.forEach { read(it) }
        return out
    }

    /**
     * 读取订阅顶层解析规则。
     *
     * <p>TVBox 新版字段名是 `parses`，旧配置里也有 `parse`，两个都认。
     * `ext` 里的 `flag` 决定规则适用的线路，`header` 是调用解析接口要带的请求头
     * （原版把这些塞进 `cat_ext` 再在客户端还原，这里直接读出来）。</p>
     */
    private fun readParseRules(obj: JsonObject, baseUrl: String): List<ParseRule> {
        val arr = obj.get("parses")?.takeIf { it.isJsonArray }?.asJsonArray
            ?: obj.get("parse")?.takeIf { it.isJsonArray }?.asJsonArray
            ?: return emptyList()

        val out = mutableListOf<ParseRule>()
        for (el in arr) {
            if (!el.isJsonObject) continue
            val o = el.asJsonObject
            val name = o.str("name").ifBlank { "解析${out.size + 1}" }
            val type = o.intOrNull("type") ?: 0
            val rawUrl = o.str("url")
            if (rawUrl.isBlank()) continue
            val url = fixRelative(rawUrl, baseUrl) ?: rawUrl
            val extEl = o.get("ext")
            val ext = when {
                extEl == null || extEl.isJsonNull -> ""
                extEl.isJsonPrimitive -> extEl.asString
                else -> extEl.toString()
            }

            var flags = emptyList<String>()
            var header = emptyMap<String, String>()
            if (ext.isNotBlank()) {
                runCatching {
                    val eo = JsonParser.parseString(ext)
                    if (eo.isJsonObject) {
                        val e = eo.asJsonObject
                        flags = readStringList(e, "flag")
                        val h = e.get("header")
                        if (h != null && h.isJsonObject) {
                            header = h.asJsonObject.entrySet().associate { (k, v) ->
                                k to if (v.isJsonPrimitive) v.asString else v.toString()
                            }
                        }
                    }
                }
            }
            out.add(ParseRule(name, type, url, ext, flags, header))
        }
        return out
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
        // TVBox 配置里常见两类「脏数据」：
        //   1. 同一条 site 被复制粘贴两遍（clun.top 的「百度」「豪华」）；
        //   2. 不同站点共用一个 key（各客户端多按下标取，不校验 key）。
        // 首页/搜索缓存、历史记录与 Compose LazyColumn 都要求 key 唯一。完全相同的
        // 重复项只保留第一条；key 冲突但内容不同的站点保留，并追加稳定的 #2/#3 后缀。
        val seenIdentities = HashSet<String>()
        val usedKeys = HashSet<String>()
        for (el in siteArr.asJsonArray) {
            if (!el.isJsonObject) continue
            val s = el.asJsonObject
            val key = s.str("key")
            val name = s.str("name")
            val api = s.str("api")
            val type = s.intOrNull("type") ?: -1
            if (key.isEmpty() || name.isEmpty()) continue
            // 只有 key/name、既没有 type 也没有 api 的条目是分享站的分组标记
            // （clun.top 的「--- 1 ---」…「--- 8 ---」），不是片源；忽略它们，
            // 不把分组标题混进站点列表标成「不可用」，也不污染可用数量。
            if (type < 0 && api.isBlank()) continue

            // ext 可能是字符串（URL/密文），也可能是内嵌对象/数组（如小雅 Alist 的全局配置）
            val ext: String? = s.get("ext")?.takeIf { !it.isJsonNull }?.let {
                if (it.isJsonPrimitive) it.asString else it.toString()
            }
            val ownJar = s.get("jar")?.takeIf { it.isJsonPrimitive }?.asString
            val jar = ownJar?.takeIf { it.isNotBlank() } ?: globalSpider
            val timeout = s.intOrNull("timeout")
            // TVBox SourceBean.playerType：站点强制播放器（10 MX / 11 Reex / 12 Kodi / 14 VLC）
            val playerType = s.intOrNull("playerType") ?: -1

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

                // 有些订阅把标准 MacCMS 接口标成 type=4（裤佬源的「👖T4」就是）。
                // api 已经是 api.php/provide/vod 时按 MacCMS 直连接口处理，不必等宿主实现 T4 协议。
                spiderKind == SpiderKind.NONE &&
                    type == 4 &&
                    api.startsWith("http", ignoreCase = true) &&
                    api.contains("api.php/provide/vod", ignoreCase = true) -> true

                spiderKind == SpiderKind.JAR &&
                    api.startsWith("csp_", ignoreCase = true) &&
                    !jarPath.isNullOrEmpty() -> true

                // JS 脚本源：api 或 spider 包是 .js，宿主已内置 QuickJS 运行时
                spiderKind == SpiderKind.SCRIPT &&
                    (api.endsWith(".js", ignoreCase = true) ||
                        api.contains(".js?", ignoreCase = true) ||
                        jarPath?.endsWith(".js", ignoreCase = true) == true ||
                        jarPath?.contains(".js?", ignoreCase = true) == true) -> true

                // Python 脚本源：api 为 .py，宿主内置 Chaquopy + pyramid（TVBox python flavor）
                spiderKind == SpiderKind.PYTHON -> true

                // 猫源：/config 的 video.sites 会给出 /spider/<key>/<type> 本地路由
                spiderKind == SpiderKind.NODE -> true

                else -> false
            }
            // TVBox 的约定是「默认都参与搜索，站点可用 searchable=0 关掉」，
            // 这里保持一致；脚本源无论如何都不参与。
            val searchable = if (!supported) false else readFlag(s, "searchable") ?: true
            val fixedApi = fixRelative(api, baseUrl) ?: api
            val fixedExt = fixRelative(ext, baseUrl)
            val fixedJar = fixRelative(jar, baseUrl)
            val identity = listOf(
                key, name, type.toString(), fixedApi, fixedExt.orEmpty(), fixedJar.orEmpty(),
                timeout?.toString().orEmpty(), playerType.toString(), searchable.toString(),
                supported.toString(),
            ).joinToString("\u0000")
            if (!seenIdentities.add(identity)) continue
            val uniqueKey = uniqueSiteKey(key, usedKeys)

            out.add(
                VodSite(
                    key = uniqueKey,
                    name = name,
                    api = fixedApi,
                    type = type,
                    ext = fixedExt,
                    subscriptionName = subscriptionName,
                    jar = fixedJar,
                    spiderKind = spiderKind,
                    timeoutSeconds = timeout,
                    declaredSearch = searchable,
                    playerType = playerType,
                    statusNote = if (supported) null else unsupportedNote(type, api, spiderKind, jarPath),
                )
            )
        }
        return out
    }

    /**
     * 保留首条的原始 key（旧版本选中状态/历史可继续命中），仅对内容不同的冲突项追加
     * `#2`、`#3`…。后缀本身也查重，因此 ["a", "a", "a#2"] 会变成 ["a", "a#2", "a#2#2"]，
     * 不会再次撞 key；结果只取决于配置顺序，重复导入保持稳定。
     */
    private fun uniqueSiteKey(base: String, used: MutableSet<String>): String {
        if (used.add(base)) return base
        var suffix = 2
        while (true) {
            val candidate = "$base#$suffix"
            if (used.add(candidate)) return candidate
            suffix++
        }
    }

    /**
     * 判定爬虫运行时类型。type=3 按 api 形态细分：`csp_` 前缀为爬虫
     * （jar 或 JS，取决于 spider 包扩展名）、http(s) 地址为脚本爬虫。
     */
    private fun classifySpiderKind(type: Int, api: String, spiderPkg: String?): SpiderKind {
        if (type != 3) return SpiderKind.NONE
        if (api.trim().startsWith("/spider/") || api.trim().startsWith("node:")) {
            return SpiderKind.NODE
        }
        val pkgPath = spiderPkg?.substringBefore(';')?.substringBefore('?')
        val pkgIsJs = !pkgPath.isNullOrEmpty() &&
            (pkgPath.endsWith(".js", ignoreCase = true) ||
                pkgPath.endsWith(".drpy", ignoreCase = true))

        // TVBox getCSP：api 本身是 .js 时直接走 JS 引擎
        if (api.endsWith(".js", ignoreCase = true) ||
            api.contains(".js?", ignoreCase = true)
        ) {
            return SpiderKind.SCRIPT
        }
        // TVBox python flavor：type=3 + .py 交给 Chaquopy PythonSpider
        if (api.endsWith(".py", ignoreCase = true) ||
            api.contains(".py?", ignoreCase = true) ||
            pkgPath?.endsWith(".py", ignoreCase = true) == true
        ) {
            return SpiderKind.PYTHON
        }
        if (api.startsWith("csp_", ignoreCase = true)) {
            // spider 包是 .js 时 csp_ 站点也走 JS 引擎
            return if (pkgIsJs) SpiderKind.SCRIPT else SpiderKind.JAR
        }
        if (api.startsWith("http", ignoreCase = true)) {
            return if (pkgIsJs) SpiderKind.SCRIPT else SpiderKind.JAR
        }
        return SpiderKind.JAR
    }

    /** 不可用原因：只说明「宿主缺什么」，不再把「需要运行时但已经具备」误标成不可播。 */
    private fun unsupportedNote(
        type: Int,
        api: String,
        kind: SpiderKind,
        jarPath: String?,
    ): String = when {
        kind == SpiderKind.SCRIPT -> "JS 脚本源 · 脚本地址缺失或不可用"
        kind == SpiderKind.PYTHON -> "Python 脚本源 · 脚本地址缺失或运行时未就绪"
        kind == SpiderKind.JAR && api.startsWith("csp_", ignoreCase = true) && jarPath.isNullOrEmpty() ->
            "缺少 spider 包地址（订阅未声明 jar/spider）"
        type == 3 -> "爬虫源类型不识别：${api.take(48)}"
        type == 0 || type == 1 -> "接口地址不可用：${api.take(48)}"
        // type=4 在 TVBox 生态里多用于体育直播/赛程接口（class 里带 @直播、@赛程），
        // 不是普通影视站，不能按 MacCMS 拼参数硬拉。
        type == 4 -> "type 4 · 直播/赛程站点，暂不支持"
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
