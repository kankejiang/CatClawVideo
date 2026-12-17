package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem
import java.util.Locale

/**
 * 直播页改版 · 纯逻辑小工具（不依赖 Compose / Android，可单测）。
 *
 * <p>把「什么屏幕用哪套布局」「频道徽标怎么取字/取色」「右侧节目单取哪几档」这些
 * 容易在改版里散落各处的判断集中到这里：手机竖屏、横屏手机、电视盒子/电视
 * （720p / 1080p / 4K、甚至 mdpi 1080p 的奇葩盒子）都走同一套规则。</p>
 */

/* ---------------------------------------------------------------------------
 * 布局形态
 * ------------------------------------------------------------------------- */

internal enum class LiveLayoutMode {
    /** 单列滚动：竖屏手机 / 竖屏平板，以及过窄的横屏手机回退。 */
    PHONE,

    /** 三栏「演播台」：左频道栏 / 中直播舞台 / 右今日节目单。 */
    TV,
}

/**
 * 选择直播页布局形态。
 *
 * <ul>
 *   <li>横屏且宽度 ≥ 780dp 才上 TV 三栏——常见 20:9 手机横屏约 850–930dp、平板横屏、
 *       电视（1080p @ xhdpi = 960×540dp、1080p @ mdpi = 1920×1080dp、720p 常见 960×540dp）
 *       都能放下。</li>
 *   <li>更窄的横屏（16:9 老手机横屏约 700dp、或 720p 按 mdpi 上报只有 640dp 宽的盒子）
 *       回退到单列滚动：三栏在 640dp 下中栏只剩 ~190dp，舞台会被压爆，滚动比挤爆好。</li>
 *   <li>高度不足 320dp（分屏 / 小窗）时任何横屏都回退，防止舞台与按钮被挤爆。</li>
 *   <li>竖屏一律 PHONE（竖屏平板也是，只是频道卡列数会变多）。</li>
 * </ul>
 */
internal fun liveLayoutMode(
    widthDp: Float,
    heightDp: Float,
    landscape: Boolean,
): LiveLayoutMode {
    if (!landscape || heightDp < 320f) return LiveLayoutMode.PHONE
    return if (widthDp >= 780f) LiveLayoutMode.TV else LiveLayoutMode.PHONE
}

/** 竖屏频道卡列数：手机 2 列，竖屏平板 3 列，大平板 4 列。 */
internal fun liveGridColumns(availableWidthDp: Float): Int = when {
    availableWidthDp >= 940f -> 4
    availableWidthDp >= 600f -> 3
    else -> 2
}

/** TV 三栏的列宽（dp）：频道栏 ≈ 27%，节目单 ≈ 20%，中栏吃剩余宽度。 */
internal fun liveTvRailWidth(widthDp: Float): Float = (widthDp * 0.27f).coerceIn(220f, 320f)

internal fun liveTvEpgWidth(widthDp: Float): Float = (widthDp * 0.20f).coerceIn(172f, 280f)

/* ---------------------------------------------------------------------------
 * 频道徽标（不依赖外链图片的「文字台标」）
 * ------------------------------------------------------------------------- */

/**
 * 一个频道的徽标拆解结果。
 *
 * @param top 小字上标（CCTV / CGTN / CETV / CH），没有就 null
 * @param main 徽标主字（1 位数字 / 2–3 字台名 / NEWS…）
 * @param toneIndex 频道主题色下标（见 LiveComponents.kt 的 [liveTonePalette]）
 */
internal data class LiveEmblemSpec(
    val top: String?,
    val main: String,
    val toneIndex: Int,
)

/**
 * 频道名 → 徽标文字 + 主题色。
 *
 * <p>旧版把 M3U 里的台标 URL 直接铺满预览区，很多源给的是 200px 糊图甚至错图，
 * 在手机上被拉成一块巨大的马赛克。改版后所有频道统一用「文字徽标」：
 * 清晰、无网络依赖、不会因为源失效而变空白；频道身份仍由 CCTV-1 / 湖南 这些
 * 观众认得的短名承担。台标 URL 仅在 EPG 等需要时另行使用。</p>
 */
internal fun liveEmblemSpec(name: String, group: String): LiveEmblemSpec {
    val raw = name.trim().ifEmpty { "频道" }
    val compact = raw.replace(" ", "").replace("　", "")
    val upper = compact.uppercase(Locale.ROOT)

    if (upper.startsWith("CGTN")) {
        val rest = compact.substring(4).trim('-', '_', ' ')
        val main = when {
            rest.isBlank() -> "NEWS"
            rest.any { it.code > 127 } -> rest.take(3)
            else -> "NEWS"
        }
        val tone = if (rest.contains("纪录") || rest.contains("纪实")) TONE_CGTN_DOC else TONE_CGTN
        return LiveEmblemSpec("CGTN", main, tone)
    }

    if (upper.startsWith("CCTV")) {
        val num = Regex("^CCTV[\\s\\-_]*(\\d+\\+?|K)?").find(compact)?.groupValues?.getOrNull(1).orEmpty()
        val tone = when {
            num == "2" -> TONE_AMBER
            num.startsWith("5") -> TONE_ORANGE
            num == "6" -> TONE_CRIMSON
            num == "14" -> TONE_ROSE
            else -> TONE_CCTV_RED
        }
        return LiveEmblemSpec("CCTV", num.ifEmpty { "综合" }, tone)
    }

    if (compact.startsWith("央视")) {
        val rest = compact.removePrefix("央视").trim('-', '_', ' ')
        val tone = when {
            rest.contains("财经") -> TONE_AMBER
            rest.contains("体育") -> TONE_ORANGE
            rest.contains("少儿") -> TONE_ROSE
            rest.contains("纪录") || rest.contains("纪实") -> TONE_SLATE
            else -> TONE_CCTV_RED
        }
        return LiveEmblemSpec("CCTV", rest.ifEmpty { "综合" }.take(3), tone)
    }

    if (upper.startsWith("CETV")) {
        val num = Regex("^CETV[\\s\\-_]*(\\d+)?").find(compact)?.groupValues?.getOrNull(1).orEmpty()
        return LiveEmblemSpec("CETV", num.ifEmpty { "教育" }, TONE_TEAL)
    }

    // 纯地址列表没有名字时解析器会给「频道 1」：做成 CH / 1，而不是「频道」两个大字
    if (raw.startsWith("频道")) {
        val n = raw.removePrefix("频道").trim('-', '_', ' ')
        return LiveEmblemSpec("CH", n.ifEmpty { "TV" }.take(3), TONE_TEAL)
    }

    // 卫视 / 地方台：去后缀取台名；3 字以内保留（黑龙江 / 内蒙古），更长的取前 2 字
    val base = raw.substringBefore(' ').substringBefore('　').substringBefore('（').substringBefore('(').trim()
    var main = base
        .removeSuffix("高清").removeSuffix("HD").removeSuffix("hd")
        .removeSuffix("卫视").removeSuffix("电视台").removeSuffix("频道").removeSuffix("台")
        .trim('-', '_', ' ')
    if (main.isEmpty()) main = raw.take(2)
    if (main.length > 3) main = main.take(2)
    return LiveEmblemSpec(null, main, liveToneForSatellite(raw, group))
}

/* 主题色下标：与 LiveComponents.kt 中 liveTonePalette 的顺序一一对应。 */
internal const val TONE_CCTV_RED = 0
internal const val TONE_ORANGE = 1
internal const val TONE_BLUE = 2
internal const val TONE_INDIGO = 3
internal const val TONE_VIOLET = 4
internal const val TONE_TEAL = 5
internal const val TONE_ROSE = 6
internal const val TONE_AMBER = 7
internal const val TONE_EMERALD = 8
internal const val TONE_CYAN = 9
internal const val TONE_ROYAL = 10
internal const val TONE_CRIMSON = 11
internal const val TONE_ELECTRIC = 12
internal const val TONE_SKY = 13
internal const val TONE_COPPER = 14
internal const val TONE_SLATE = 15
internal const val TONE_CGTN = 10
internal const val TONE_CGTN_DOC = 15

/** 几家常卫视给固定色相，观众切过来一眼能认；其余按频道名哈希稳定取色。 */
private val FamousSatelliteTones = listOf(
    "湖南" to TONE_ORANGE,
    "浙江" to TONE_BLUE,
    "江苏" to TONE_CRIMSON,
    "东方" to TONE_COPPER,
    "北京" to TONE_ROYAL,
    "安徽" to TONE_EMERALD,
    "广东" to TONE_SKY,
    "深圳" to TONE_ELECTRIC,
)

private val SatelliteTonePalette = intArrayOf(
    TONE_ORANGE, TONE_BLUE, TONE_INDIGO, TONE_VIOLET, TONE_TEAL, TONE_ROSE, TONE_AMBER,
    TONE_EMERALD, TONE_CYAN, TONE_ROYAL, TONE_CRIMSON, TONE_ELECTRIC, TONE_SKY, TONE_COPPER,
)

internal fun liveToneForSatellite(name: String, group: String): Int {
    if (group == "其他" || group == "教育" || name.startsWith("CETV")) return TONE_TEAL
    FamousSatelliteTones.firstOrNull { name.startsWith(it.first) }?.let { return it.second }
    val hash = name.hashCode() and 0x7fffffff
    return SatelliteTonePalette[hash % SatelliteTonePalette.size]
}

/* ---------------------------------------------------------------------------
 * 节目单窗口
 * ------------------------------------------------------------------------- */

internal data class LiveNowNext(val current: EpgItem?, val next: EpgItem?)

/** 当前正在播出的节目与接下来一档（没有正在播时退化为「下一档未开始」）。 */
internal fun liveNowNext(items: List<EpgItem>, nowMs: Long): LiveNowNext {
    val current = items.firstOrNull { it.isLive(nowMs) }
    val next = if (current != null) {
        items.firstOrNull { it.startMs >= current.endMs }
    } else {
        items.firstOrNull { it.startMs > nowMs }
    }
    return LiveNowNext(current, next)
}

/**
 * 横屏右栏的节目单窗口：以正在播出的一档为锚，向前留 [past] 条、向后留 [future] 条。
 * 拿不到正在播出的节目时，以「下一档未开始」为锚；都没有就取末尾几条。
 */
internal fun liveEpgWindow(
    items: List<EpgItem>,
    nowMs: Long,
    past: Int = 2,
    future: Int = 4,
): List<EpgItem> {
    if (items.isEmpty()) return emptyList()
    val liveIndex = items.indexOfFirst { it.isLive(nowMs) }
    if (liveIndex >= 0) {
        val from = (liveIndex - past).coerceAtLeast(0)
        val to = (liveIndex + future + 1).coerceAtMost(items.size)
        return items.subList(from, to)
    }
    val nextIndex = items.indexOfFirst { it.startMs > nowMs }
    if (nextIndex < 0) return items.takeLast((past + future + 1).coerceAtMost(items.size))
    val from = (nextIndex - past).coerceAtLeast(0)
    val to = (nextIndex + future + 1).coerceAtMost(items.size)
    return items.subList(from, to)
}
