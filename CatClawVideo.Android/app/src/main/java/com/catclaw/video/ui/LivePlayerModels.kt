package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.ceil
import kotlin.math.roundToInt

/**
 * 新版直播播放页（ON AIR · LIVE PLAYER）的纯逻辑模型与可单测辅助。
 *
 * <p>与点播播放页（PlayerScreen）完全分开：这里只有直播语义 —— 正在播出 / 接下来、
 * 只读节目进度、线路（多源合并）、回看、缓冲超时换源与直播状态 pill。</p>
 */

/** 播放页面板：频道列表 / 节目单 / 播放设置，共用一个抽屉 + 顶部 tab。 */
internal enum class LivePlayerPanel { CHANNELS, EPG, SETTINGS }

internal enum class LivePlayerPillKind { LIVE, REPLAY, PAUSED, BUFFERING, ERROR }

/**
 * 播放页的「逻辑频道」：同名同分组的多条地址合并为一个频道的多条线路，
 * 对齐 TVBox `LiveChannelItem.channelUrls / sourceIndex`。
 */
internal data class LiveEntry(
    val name: String,
    val group: String,
    val sources: List<LiveChannel>,
) {
    val favoriteKey: String get() = "$group#$name"
}

/** 扁平频道列表 → 逻辑频道（保留首次出现顺序）。 */
internal fun buildLiveEntries(channels: List<LiveChannel>): List<LiveEntry> {
    val map = LinkedHashMap<String, MutableList<LiveChannel>>()
    channels.forEach { ch ->
        map.getOrPut("${ch.group}#${ch.name}") { mutableListOf() }.add(ch)
    }
    return map.values.map { list -> LiveEntry(list.first().name, list.first().group, list) }
}

/**
 * 进入播放页时初始线路：同一逻辑频道里，列表选中的那条线路排第几就从第几条开始。
 * （原来的实现固定从第 1 条起播，会让列表里点「同名频道第 2 条线路」时预览与播放页对不上。）
 */
internal fun liveInitialSourceIndex(
    entries: List<LiveEntry>,
    entryIndex: Int,
    initialUrl: String,
): Int = entries.getOrNull(entryIndex)
    ?.sources
    ?.indexOfFirst { it.url == initialUrl }
    ?.coerceAtLeast(0)
    ?: 0

/**
 * 播放页节目卡（「正在播出 / 回看中」）的展示模型。
 *
 * <p>直播不提供可拖动进度：进度条只读，只用于展示当前节目的时间位置；
 * 回看态没有进度条，改显示回看节目的日期时间段。</p>
 */
internal data class LivePlayerProgramUi(
    val tag: String,
    val title: String,
    val startText: String,
    val endText: String,
    val progress: Float?,
    /** 竖屏节目卡右下：已播 67% · 剩 18 分 / 回看节目 · 已播完 */
    val progressText: String,
    /** 电视底栏紧凑文案：已播 67% / 回看节目 · 已播完 */
    val shortText: String,
    /** 回看时间段：今天 06:00 — 08:30；直播态为 20:06 — 21:00 */
    val rangeText: String,
    val nextTag: String,
    val nextText: String,
    val isReplay: Boolean,
    /** 节目单尚未加载完且没有当前节目 */
    val waiting: Boolean,
)

/**
 * 根据 EPG / 回看态 / 当前时间构建节目卡。
 *
 * @param replayItem 非空 = 正在回看往期节目
 * @param replayDayOffset 回看节目所属日期相对今天（-3..3，用于「今天 / 昨天 / MM-dd」）
 */
internal fun livePlayerProgramUi(
    epgItems: List<EpgItem>,
    epgLoading: Boolean,
    replayItem: EpgItem?,
    replayDayOffset: Int = 0,
    nowMs: Long = System.currentTimeMillis(),
): LivePlayerProgramUi {
    val live = epgItems.firstOrNull { it.isLive(nowMs) }
    val upcoming = epgItems
        .filter { !it.isLive(nowMs) && it.startMs > nowMs }
        .sortedBy { it.startMs }
    val nextTwo = upcoming.take(2)
        .joinToString(" · ") { "${formatEpgTime(it.startMs)} ${it.title}" }
        .ifBlank { "暂无预告" }

    if (replayItem != null) {
        val day = epgDayLabel(replayDayOffset, nowMs)
        return LivePlayerProgramUi(
            tag = "回看中",
            title = replayItem.title,
            startText = formatEpgTime(replayItem.startMs),
            endText = formatEpgTime(replayItem.endMs),
            progress = null,
            progressText = "回看节目 · 已播完",
            shortText = "回看节目 · 已播完",
            rangeText = "$day ${formatEpgTime(replayItem.startMs)} — ${formatEpgTime(replayItem.endMs)}",
            nextTag = "正在直播",
            nextText = live?.let { "${formatEpgTime(it.startMs)} ${it.title}" } ?: "当前正在直播",
            isReplay = true,
            waiting = false,
        )
    }

    if (live != null) {
        val progress = live.progress(nowMs)
        val pct = (progress * 100f).roundToInt().coerceIn(0, 100)
        val remainMin = ceil((live.endMs - nowMs).coerceAtLeast(0L) / 60000.0).toInt()
        return LivePlayerProgramUi(
            tag = "正在播出",
            title = live.title,
            startText = formatEpgTime(live.startMs),
            endText = formatEpgTime(live.endMs),
            progress = progress,
            progressText = "已播 $pct% · 剩 $remainMin 分",
            shortText = "已播 $pct%",
            rangeText = "${formatEpgTime(live.startMs)} — ${formatEpgTime(live.endMs)}",
            nextTag = "接下来",
            nextText = nextTwo,
            isReplay = false,
            waiting = false,
        )
    }

    if (epgLoading) {
        return LivePlayerProgramUi(
            tag = "节目单",
            title = "正在加载节目单…",
            startText = "",
            endText = "",
            progress = null,
            progressText = "",
            shortText = "",
            rangeText = "节目单加载中…",
            nextTag = "接下来",
            nextText = "—",
            isReplay = false,
            waiting = true,
        )
    }

    return LivePlayerProgramUi(
        tag = "正在播出",
        title = "暂无节目信息",
        startText = "",
        endText = "",
        progress = null,
        progressText = "",
        shortText = "",
        rangeText = "",
        nextTag = "接下来",
        nextText = nextTwo,
        isReplay = false,
        waiting = false,
    )
}

/** 竖屏「今日节目单 · 接下来」用的后续节目（最多 [limit] 条）。 */
internal fun livePlayerUpcoming(
    epgItems: List<EpgItem>,
    nowMs: Long = System.currentTimeMillis(),
    limit: Int = 3,
): List<EpgItem> = epgItems
    .filter { !it.isLive(nowMs) && it.startMs > nowMs }
    .sortedBy { it.startMs }
    .take(limit)

/** 线路文案：单线路不写 1/1；多线路显示 x/y。 */
internal fun livePlayerSourceLabel(index: Int, total: Int): String =
    if (total > 1) "线路 ${index + 1}/$total" else "线路 1"

/** 竖屏操作块 / 设置里的小号线路文案：1/2 或 1。 */
internal fun livePlayerSourceShort(index: Int, total: Int): String =
    if (total > 1) "${index + 1}/$total" else "1"

/** 频道号：逻辑频道顺序号（与数字键直达、旧版 #N 一致），两位补零。 */
internal fun livePlayerChannelNo(index: Int): String =
    "CH " + (index + 1).coerceAtLeast(1).toString().padStart(2, '0')

internal fun livePlayerChannelShort(index: Int): String =
    (index + 1).coerceAtLeast(1).toString().padStart(2, '0')

internal fun formatLiveClock(nowMs: Long = System.currentTimeMillis()): String =
    SimpleDateFormat("HH:mm", Locale.US).format(Date(nowMs))

/** 直播叠加的网速文本（沿用旧版格式）。 */
internal fun formatLiveSpeed(bps: Long): String = when {
    bps <= 0 -> "0 KB/s"
    bps < 1024 -> "$bps B/s"
    bps < 1024 * 1024 -> String.format(Locale.US, "%.1f KB/s", bps / 1024.0)
    else -> String.format(Locale.US, "%.1f MB/s", bps / (1024.0 * 1024.0))
}

/**
 * 视频分辨率文案：按高度归到 4K / 1080P / 720P / 480P；未知返回 null。
 * （TVBox LIVE_SHOW_RESOLUTION 的语义，但比旧版 1920 x 1080 更贴近手机 UI 的「1080P」）
 */
internal fun livePlayerResolution(width: Int, height: Int): String? {
    if (width <= 0 || height <= 0) return null
    val shortSide = minOf(width, height)
    return when {
        shortSide >= 2160 -> "4K"
        shortSide >= 1080 -> "1080P"
        shortSide >= 720 -> "720P"
        shortSide >= 480 -> "480P"
        else -> "${width}×${height}"
    }
}

/** 状态 pill 的优先级：错误 > 暂停 > 缓冲 > 回看 > 直播。 */
internal fun livePlayerPillKind(
    paused: Boolean,
    buffering: Boolean,
    hasError: Boolean,
    isReplay: Boolean,
): LivePlayerPillKind = when {
    hasError -> LivePlayerPillKind.ERROR
    paused -> LivePlayerPillKind.PAUSED
    buffering -> LivePlayerPillKind.BUFFERING
    isReplay -> LivePlayerPillKind.REPLAY
    else -> LivePlayerPillKind.LIVE
}

internal fun livePlayerPillText(kind: LivePlayerPillKind): String = when (kind) {
    LivePlayerPillKind.LIVE -> "直播中"
    LivePlayerPillKind.REPLAY -> "回看"
    LivePlayerPillKind.PAUSED -> "已暂停"
    LivePlayerPillKind.BUFFERING -> "缓冲中"
    LivePlayerPillKind.ERROR -> "直播中断"
}

/** 直播叠加（时钟 / 网速 / 分辨率）里「分辨率」开关是否应显示内容：仅拿到画面尺寸后显示。 */
internal fun livePlayerResolutionVisible(enabled: Boolean, width: Int, height: Int): Boolean =
    enabled && livePlayerResolution(width, height) != null

/** 超时自动换源秒数：TVBox LIVE_CONNECT_TIMEOUT = 5 / 10 / 15 / 20 / 25 / 30 秒。 */
internal fun livePlayerTimeoutSeconds(index: Int): Int = (index.coerceIn(0, 5) + 1) * 5

/** 设置面板里点一行循环超时时间：5 → 10 → … → 30 → 5。 */
internal fun nextLivePlayerTimeoutIndex(index: Int): Int = (index.coerceIn(0, 5) + 1) % 6

internal data class LivePlayerPanelMeta(
    val eyebrow: String,
    val title: String,
)

internal fun livePlayerPanelMeta(panel: LivePlayerPanel): LivePlayerPanelMeta = when (panel) {
    LivePlayerPanel.CHANNELS -> LivePlayerPanelMeta("LIVE CHANNELS", "切换频道")
    LivePlayerPanel.EPG -> LivePlayerPanelMeta("PROGRAM GUIDE", "节目单")
    LivePlayerPanel.SETTINGS -> LivePlayerPanelMeta("LIVE SETTINGS", "播放设置")
}

/**
 * 新版直播播放页的 UI 状态（由 LivePlayerScreen 装配；@Preview 用样例构造）。
 *
 * <p>所有字段都是不可变快照；Compose UI 只读它 + 调用 [LivePlayerActions]。</p>
 */
internal data class LivePlayerUiState(
    val entries: List<LiveEntry>,
    val index: Int,
    val sourceIndex: Int,
    val favorites: Set<String>,
    val nowMs: Long,
    val program: LivePlayerProgramUi,
    val upcoming: List<EpgItem>,
    val epgItems: List<EpgItem>,
    val epgLoading: Boolean,
    val epgDayOffset: Int,
    val canReplay: Boolean,
    val paused: Boolean,
    val buffering: Boolean,
    val error: String?,
    val panel: LivePlayerPanel?,
    val controlsVisible: Boolean,
    val numberBuffer: String,
    val zapEntryIndex: Int?,
    val clock: String,
    val dateLabel: String,
    val showTime: Boolean,
    val showSpeed: Boolean,
    val showResolution: Boolean,
    val resolutionText: String?,
    val speedText: String?,
    val timeoutIndex: Int,
    val toast: String?,
    val isLandscape: Boolean,
) {
    val entry: LiveEntry? get() = entries.getOrNull(index)
    val source: LiveChannel? get() = entry?.sources?.getOrNull(sourceIndex)
    val sourceCount: Int get() = entry?.sources?.size ?: 0
    val sourceLabel: String get() = livePlayerSourceLabel(sourceIndex, sourceCount)
    val isFavorite: Boolean get() = entry?.let { it.favoriteKey in favorites } == true
    val pillKind: LivePlayerPillKind
        get() = livePlayerPillKind(paused = paused, buffering = buffering, hasError = error != null, isReplay = program.isReplay)
    val pillText: String get() = livePlayerPillText(pillKind)
    val canGoFullscreen: Boolean get() = !isLandscape
}

/** UI 回调集合；由 LivePlayerScreen 装配，@Preview 可全部留空。 */
internal class LivePlayerActions(
    val onBack: () -> Unit = {},
    val onEnterFullscreen: () -> Unit = {},
    val onTogglePause: () -> Unit = {},
    val onRetry: () -> Unit = {},
    val onPickLine: (Int) -> Unit = {},
    val onPickChannel: (Int) -> Unit = {},
    val onPrevChannel: () -> Unit = {},
    val onNextChannel: () -> Unit = {},
    val onToggleFavorite: (Int) -> Unit = {},
    val onOpenPanel: (LivePlayerPanel) -> Unit = {},
    val onClosePanel: () -> Unit = {},
    val onEpgDayChange: (Int) -> Unit = {},
    val onEpgPick: (EpgItem) -> Unit = {},
    val onEpgReplay: (EpgItem) -> Unit = {},
    val onReloadEpg: () -> Unit = {},
    val onGoLive: () -> Unit = {},
    val onToggleShowTime: () -> Unit = {},
    val onToggleShowSpeed: () -> Unit = {},
    val onToggleShowResolution: () -> Unit = {},
    val onCycleTimeout: () -> Unit = {},
    val onVideoTap: () -> Unit = {},
    /** 双击画面：暂停 / 继续。单击只负责唤出 / 收起控制层。 */
    val onVideoDoubleTap: () -> Unit = {},
)
