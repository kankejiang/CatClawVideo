package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.tooling.preview.Preview
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.ui.components.CatClawBottomBar
import com.catclaw.video.ui.components.CatClawSideRail
import com.catclaw.video.ui.components.MainTab
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.CatClawTheme

/**
 * 直播页改版 · Compose 预览样例（Android Studio @Preview，不参与运行时）。
 *
 * <p>本机没有可用的硬件加速模拟器（嵌套虚拟化不可用），所以把新直播页的手机 / 电视
 * 布局做成可预览样例，方便在 Android Studio 的 Preview 面板直接核对：手机竖屏
 * 390×844、小屏 320×640、长列表 390×1300；电视 960×540 / 800×480 / 1280×720；
 * 横屏手机 853×394。数据均为演示数据，不参与运行时。</p>
 */

private fun buildDemoChannels(): List<LiveChannel> {
    val cctv = listOf(
        "CCTV-1 综合", "CCTV-2 财经", "CCTV-3 综艺", "CCTV-4 中文国际", "CCTV-5 体育",
        "CCTV-5+ 体育赛事", "CCTV-6 电影", "CCTV-8 电视剧", "CCTV-9 纪录", "CCTV-13 新闻",
        "CGTN", "央视新闻",
    )
    val satellite = listOf(
        "湖南卫视", "浙江卫视", "江苏卫视", "东方卫视", "北京卫视", "安徽卫视",
        "广东卫视", "深圳卫视", "黑龙江卫视",
    )
    val result = mutableListOf<LiveChannel>()
    cctv.forEachIndexed { index, name ->
        result += LiveChannel(
            name = name,
            group = "央视",
            logo = null,
            url = "http://127.0.0.1:8080/live/cctv$index.m3u8",
            catchupSource = "http://127.0.0.1:8080/catchup?start={start}&end={end}",
            catchupDays = 7,
        )
    }
    satellite.forEachIndexed { index, name ->
        result += LiveChannel(
            name = name,
            group = "卫视",
            logo = null,
            url = "http://127.0.0.1:8080/live/sat$index.m3u8",
            catchupSource = if (index < 4) "http://127.0.0.1:8080/catchup?start={start}&end={end}" else null,
            catchupDays = if (index < 4) 7 else 0,
        )
    }
    result += LiveChannel(
        name = "CETV-1 中国教育",
        group = "其他",
        logo = null,
        url = "http://127.0.0.1:8080/live/cetv.m3u8",
    )
    return result
}

/** 以「当前整点」为正在播出的一档，构造一份带上一档 / 下一档的演示节目单。 */
private fun buildDemoEpg(): List<EpgItem> {
    val now = System.currentTimeMillis()
    val hour = 3_600_000L
    val base = now - now % hour
    val titles = listOf(
        "朝闻天下", "生活圈", "上午剧场《父母爱情》", "新闻30分",
        "黄金档剧场《大江大河》第 12 集", "晚间新闻", "航拍中国 第四季", "电视剧《县委大院》第 9 集",
        "纪录片《舌尖上的中国》", "午夜剧场",
    )
    return titles.mapIndexed { index, title ->
        EpgItem(
            title = title,
            startMs = base + (index - 3) * hour,
            endMs = base + (index - 2) * hour,
        )
    }
}

private val demoChannels = buildDemoChannels()
private val demoEpg = buildDemoEpg()

private val demoModel = LiveUiModel(
    urls = listOf(
        "http://127.0.0.1:8080/live.m3u",
        "https://m3u.002397.xyz/tv/live.m3u",
        "https://iptv.112114.xyz/live.m3u",
    ),
    currentUrl = "http://127.0.0.1:8080/live.m3u",
    mergeAll = false,
    channels = demoChannels,
    visibleChannels = demoChannels.filter { it.group == "央视" },
    groups = listOf("央视", "卫视", "其他"),
    selectedGroup = "央视",
    selectedChannel = demoChannels.first(),
    selectedNumber = 1,
    favorites = setOf("央视#CCTV-1 综合", "央视#CCTV-5 体育", "卫视#湖南卫视"),
    favoritesOnly = false,
    favoriteCount = 3,
    query = "",
    epg = demoEpg,
    epgLoading = false,
    canReplay = true,
)

private val demoActions = LiveUiActions(
    selectGroup = {},
    setQuery = {},
    toggleFavoritesOnly = {},
    selectChannel = {},
    play = {},
    toggleFavorite = {},
    openEpg = {},
    openSources = {},
    pickSource = {},
    pickMerge = {},
    replay = { _, _ -> },
    reloadEpg = {},
    clearFilters = {},
)

@Composable
private fun PhoneFrame(content: @Composable () -> Unit) {
    CatClawTheme {
        Column(modifier = Modifier.fillMaxSize().background(CatClaw.colors.background)) {
            LivePhoneHeader(
                meta = "57 个频道 · 3 个分组",
                onOpenSources = {},
                sourceSummary = "127.0.0.1",
                sourceCount = 3,
            )
            Box(modifier = Modifier.weight(1f)) { content() }
            CatClawBottomBar(selected = MainTab.Live, onSelect = {})
        }
    }
}

@Composable
private fun TvFrame(content: @Composable () -> Unit) {
    CatClawTheme {
        Row(modifier = Modifier.fillMaxSize().background(CatClaw.colors.background)) {
            CatClawSideRail(
                selected = MainTab.Live,
                onSelect = {},
                onSettings = {},
                modifier = Modifier.fillMaxHeight(),
            )
            Box(modifier = Modifier.weight(1f).fillMaxHeight()) { content() }
        }
    }
}

// ---------- 手机竖屏 ----------

@Preview(name = "phone-390x844", widthDp = 390, heightDp = 844, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LivePhonePreview() {
    PhoneFrame { LivePhoneContent(model = demoModel, actions = demoActions) }
}

@Preview(name = "phone-small-320x640", widthDp = 320, heightDp = 640, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LivePhoneSmallPreview() {
    PhoneFrame { LivePhoneContent(model = demoModel, actions = demoActions) }
}

@Preview(name = "phone-long-390x1300", widthDp = 390, heightDp = 1300, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LivePhoneLongPreview() {
    PhoneFrame { LivePhoneContent(model = demoModel, actions = demoActions) }
}

// ---------- 电视 / 横屏 ----------

@Preview(name = "tv-960x540", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LiveTvPreview() {
    TvFrame { LiveTvContent(model = demoModel, actions = demoActions) }
}

@Preview(name = "tv-800x480", widthDp = 800, heightDp = 480, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LiveTvSmallPreview() {
    TvFrame { LiveTvContent(model = demoModel, actions = demoActions) }
}

@Preview(name = "tv-1280x720", widthDp = 1280, heightDp = 720, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LiveTvLargePreview() {
    TvFrame { LiveTvContent(model = demoModel, actions = demoActions) }
}

@Preview(name = "phone-landscape-853x394", widthDp = 853, heightDp = 394, showBackground = true, backgroundColor = 0xFF07080C)
@Composable
fun LivePhoneLandscapePreview() {
    TvFrame { LiveTvContent(model = demoModel, actions = demoActions) }
}
