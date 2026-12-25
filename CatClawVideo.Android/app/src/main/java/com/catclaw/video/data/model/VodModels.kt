package com.catclaw.video.data.model

/**
 * 站点类型。对应 MAUI 版 `VodSiteInfo.Type` 与 `VodSpiderKind`。
 *
 * TVBox 约定的 `site.type`：0=xml、1=json(MacCMS)、3=spider。
 * spider 再按 api 形态细分为 jar/dex 与 JS 脚本。
 */
enum class SpiderKind {
    /** 非爬虫源（MacCMS json/xml 等直接按 API 协议取数） */
    NONE,

    /** Java jar/dex 爬虫（api 形如 csp_Xxx） */
    JAR,

    /** 脚本爬虫（api 为 http(s) .js / drp 地址） */
    SCRIPT,

    /** Python 爬虫（api 为 .py，走 Chaquopy + TVBox pyramid 运行时） */
    PYTHON,

    /** 猫源 Node.js bundle（api 为 /spider/<key>/3，由内置 Node 运行时执行） */
    NODE,
}

/** 影视站点（订阅解析后的统一描述，跨 TVBox / 影视仓多仓格式）。 */
data class VodSite(
    /** 站点唯一标识（TVBox 源的 key） */
    val key: String,
    /** 显示名称 */
    val name: String,
    /** 站点 API 地址（MacCMS 接口 / csp_ 协议 / spider 等） */
    val api: String,
    /** 源类型：0=xml、1=json、3=spider */
    val type: Int,
    /** spider 源的 ext（URL 或内嵌 json） */
    val ext: String? = null,
    /** 所属订阅 */
    val subscriptionName: String = "",
    /** spider 包地址（"url;md5;hash"，也可能是伪装成 .jpg 的 jar） */
    val jar: String? = null,
    /** 爬虫运行时类型 */
    val spiderKind: SpiderKind = SpiderKind.NONE,
    /** 请求超时（秒），来自订阅配置 */
    val timeoutSeconds: Int? = null,
    /** 不可播原因；可播为 null */
    val statusNote: String? = null,
    /** 是否声明了站内搜索接口（用于封面兜底检索） */
    val declaredSearch: Boolean = false,
    /** 站点指定的播放器编号（TVBox `playerType`）；-1 = 跟随全局默认 */
    val playerType: Int = -1,
) {
    val playable: Boolean get() = statusNote == null
}

/** 分类。 */
data class VodCategory(
    val id: String,
    val name: String,
    /** 多维筛选器（对应 TVBox homeContent 的 filters[type_id]）；空 = 该站不提供 */
    val filters: List<VodFilterGroup> = emptyList(),
)

data class VodFilterGroup(
    val key: String,
    val name: String,
    val values: List<VodFilterValue> = emptyList(),
)

data class VodFilterValue(
    val display: String,
    val param: String,
)

/** 影片条目。 */
data class VodItem(
    val id: String,
    val sourceKey: String,
    val title: String,
    val cover: String? = null,
    val category: String? = null,
    val year: String? = null,
    val area: String? = null,
    val remarks: String? = null,
    val score: Double = 0.0,
    /** 来源站点名（跨站聚合列表展示用） */
    val siteName: String? = null,
    /** 操作入口卡片的 action JSON（非空表示不是影片而是入口） */
    val action: String = "",
    /** vod_tag：folder/cover 表示这是一层目录，点进去要重新拉列表 */
    val tag: String = "",
    /** vod_content：剧情简介（多数站点只在详情接口返回；HTML 已清洗成纯文本） */
    val content: String? = null,
)

/** 播放线路（一条线路含全部剧集）。 */
data class VodPlaySource(
    val name: String,
    val episodes: List<VodEpisode> = emptyList(),
)

/** 单集。 */
data class VodEpisode(
    val name: String,
    val url: String,
    /** 线路 flag（vod_play_from 的值；spider 常按它分支解析） */
    val flag: String? = null,
)

/**
 * 详情接口（`detailContent` / `ac=videolist&ids=`）的返回：线路 + 简介。
 *
 * <p>简介单独成字段而不是塞回 [VodItem]：详情页拿到的是**这一集条目**的实时结果，
 * 而 [VodItem] 可能来自列表/历史/收藏（那些地方通常没有 `vod_content`）。</p>
 */
data class VodDetail(
    val sources: List<VodPlaySource> = emptyList(),
    val content: String? = null,
    /** 导演（详情接口 `vod_director` / XML `director`），可能为空。 */
    val director: String? = null,
    /** 编剧（详情接口 `vod_writer`），可能为空。 */
    val writers: String? = null,
    /** 演员名列表（`vod_actor` 按常见分隔符拆分）。 */
    val actors: List<String> = emptyList(),
    /** 外部演职员接口补出的富信息（头像 / 角色），源字段通常没有这些。 */
    val cast: List<CastMember> = emptyList(),
)

/** 演职员条目：姓名、角色名与可选的演员头像 URL。 */
data class CastMember(
    val name: String,
    val character: String? = null,
    val avatarUrl: String? = null,
    val doubanId: String? = null,
)

/** 把 `vod_actor` / `vod_director` 这类多人文本拆成可展示的姓名列表。 */
fun parsePeople(raw: String?): List<String> {
    if (raw.isNullOrBlank()) return emptyList()
    return raw
        .trim()
        .split(Regex("[,，、/|;；]"))
        .map { it.trim().trim(' ', '\t', '\u3000') }
        .filter { it.isNotEmpty() && it != "未知" && it != "暂无" }
        .distinct()
}

/** 播放请求（进入播放页的统一参数）。 */
data class PlayRequest(
    val title: String,
    val url: String,
    /** 爬虫给的失败原因；网盘源尤其重要（如「夸克盘容量不足」），此时 url 为空 */
    val message: String = "",
    val referer: String? = null,
    val userAgent: String? = null,
    /** 完整请求头（TVBox spider header 全量透传） */
    val headers: Map<String, String> = emptyMap(),
    /** 是否需要网页嗅探（parse=1） */
    val needsSniff: Boolean = false,
    /** 线路 flag（vod_play_from）：订阅 parse 规则按它匹配，可空 */
    val flag: String? = null,
)

/**
 * 订阅顶层解析规则（TVBox `parses` / `parse` 数组）。
 *
 * <p>[type]：0=网页嗅探（WebView），1=JSON 解析接口（GET 后返回直链）。
 * 本项目当前实现 type=1；type=0 保留配置供后续 WebView 超级解析使用。</p>
 */
data class ParseRule(
    val name: String,
    val type: Int,
    val url: String,
    /** 原始 ext（JSON 文本），TVBox 用它携带 flag 列表与请求头 */
    val ext: String = "",
    /** ext.flag：这条规则只对哪些线路生效；空 = 全部线路 */
    val flags: List<String> = emptyList(),
    /** ext.header：调用解析接口时附加的请求头 */
    val header: Map<String, String> = emptyMap(),
)
