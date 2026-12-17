package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.video.data.live.EpgItem
import java.util.Calendar

/**
 * 新版直播播放页的 Compose @Preview（仅 main 源集：debug/ 目录会被 .gitignore 忽略）。
 *
 * <p>真实画面由 ExoPlayer 渲染；这里用渐变 + 文案占位，方便在 Android Studio 里
 * 直接查看竖屏控制台 / 电视叠加 / 手机横屏 / 回看 / 暂停 / 缓冲 / 错误与三种面板。</p>
 */

private const val MINUTE_MS = 60_000L
private const val HOUR_MS = 60 * MINUTE_MS

private fun previewNowMs(): Long {
    val cal = Calendar.getInstance()
    cal.set(Calendar.HOUR_OF_DAY, 20)
    cal.set(Calendar.MINUTE, 42)
    cal.set(Calendar.SECOND, 0)
    cal.set(Calendar.MILLISECOND, 0)
    return cal.timeInMillis
}

private fun previewChannels(): List<LiveChannel> = listOf(
    LiveChannel("CCTV-1 综合", "央视", null, "http://tv.example.com/cctv1/1.m3u8", "CCTV1", "append", "http://tv.example.com/catchup?start={start}&end={end}", 3),
    LiveChannel("CCTV-1 综合", "央视", null, "http://tv-backup.example.com/cctv1/2.m3u8", "CCTV1", "append", "http://tv-backup.example.com/catchup?start={start}&end={end}", 3),
    LiveChannel("CCTV-2 财经", "央视", null, "http://tv.example.com/cctv2/1.m3u8", "CCTV2"),
    LiveChannel("CCTV-3 综艺", "央视", null, "http://tv.example.com/cctv3/1.m3u8", "CCTV3"),
    LiveChannel("CCTV-4 中文国际", "央视", null, "http://tv.example.com/cctv4/1.m3u8", "CCTV4"),
    LiveChannel("CCTV-5 体育", "央视", null, "http://tv.example.com/cctv5/1.m3u8", "CCTV5", "append", "http://tv.example.com/catchup?start={start}&end={end}", 3),
    LiveChannel("CCTV-5 体育", "央视", null, "http://tv-backup.example.com/cctv5/2.m3u8", "CCTV5", "append", "http://tv-backup.example.com/catchup?start={start}&end={end}", 3),
    LiveChannel("CCTV-6 电影", "央视", null, "http://tv.example.com/cctv6/1.m3u8", "CCTV6"),
    LiveChannel("湖南卫视", "卫视", null, "http://tv.example.com/hunan/1.m3u8", "湖南卫视"),
    LiveChannel("浙江卫视", "卫视", null, "http://tv.example.com/zhejiang/1.m3u8", "浙江卫视"),
    LiveChannel("江苏卫视", "卫视", null, "http://tv.example.com/jiangsu/1.m3u8", "江苏卫视"),
    LiveChannel("东方卫视", "卫视", null, "http://tv.example.com/dongfang/1.m3u8", "东方卫视"),
    LiveChannel("北京卫视", "卫视", null, "http://tv.example.com/beijing/1.m3u8", "北京卫视"),
)

private fun previewEpg(now: Long): List<EpgItem> = listOf(
    EpgItem("朝闻天下", now - 8 * HOUR_MS, now - 6 * HOUR_MS),
    EpgItem("今日说法", now - 4 * HOUR_MS, now - 3 * HOUR_MS),
    EpgItem("黄金档剧场 · 灯火里的中国", now - 36 * MINUTE_MS, now + 18 * MINUTE_MS),
    EpgItem("晚间新闻", now + 18 * MINUTE_MS, now + 48 * MINUTE_MS),
    EpgItem("焦点访谈", now + 48 * MINUTE_MS, now + 63 * MINUTE_MS),
    EpgItem("电视剧 · 山海之间", now + 63 * MINUTE_MS, now + 123 * MINUTE_MS),
    EpgItem("新闻1+1", now + 123 * MINUTE_MS, now + 153 * MINUTE_MS),
)

private fun previewState(
    panel: LivePlayerPanel? = null,
    replay: Boolean = false,
    paused: Boolean = false,
    buffering: Boolean = false,
    error: String? = null,
    isLandscape: Boolean = true,
    numberBuffer: String = "",
): LivePlayerUiState {
    val now = previewNowMs()
    val entries = buildLiveEntries(previewChannels())
    val epg = previewEpg(now)
    val replayItem = if (replay) EpgItem("今日说法", now - 4 * HOUR_MS, now - 3 * HOUR_MS) else null
    return LivePlayerUiState(
        entries = entries,
        index = 0,
        sourceIndex = 0,
        favorites = setOf("央视#CCTV-1 综合"),
        nowMs = now,
        program = livePlayerProgramUi(epg, epgLoading = false, replayItem = replayItem, replayDayOffset = 0, nowMs = now),
        upcoming = livePlayerUpcoming(epg, now, 3),
        epgItems = epg,
        epgLoading = false,
        epgDayOffset = 0,
        canReplay = true,
        paused = paused,
        buffering = buffering,
        error = error,
        panel = panel,
        controlsVisible = true,
        numberBuffer = numberBuffer,
        zapEntryIndex = null,
        clock = "20:42",
        dateLabel = "12月17日 · 周四",
        showTime = true,
        showSpeed = true,
        showResolution = true,
        resolutionText = "1080P",
        speedText = "2.4 MB/s",
        timeoutIndex = 1,
        toast = null,
        isLandscape = isLandscape,
    )
}

/** Preview 用占位「直播画面」；真实 ExoPlayer 画面不会出现在 @Preview 中。 */
@Composable
private fun PreviewVideoBackdrop(modifier: Modifier = Modifier) {
    Box(
        modifier = modifier.background(
            Brush.linearGradient(
                listOf(Color(0xFF0A1D2E), Color(0xFF123743), Color(0xFF3B2C22), Color(0xFF10141C)),
            ),
        ),
        contentAlignment = Alignment.Center,
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text("LIVE", color = Color.White.copy(alpha = 0.14f), fontFamily = FontFamily.Monospace, fontSize = 54.sp, fontWeight = FontWeight.Bold, letterSpacing = 8.sp)
            Text("示例直播画面 · 真实播放由 ExoPlayer 渲染", color = Color.White.copy(alpha = 0.32f), fontSize = 10.sp)
        }
    }
}

@Composable
private fun PreviewPortrait(state: LivePlayerUiState) {
    Box(Modifier.fillMaxSize().background(Color(0xFF07090E))) {
        LivePlayerPortrait(state, LivePlayerActions(), video = { PreviewVideoBackdrop(it) })
    }
}

@Composable
private fun PreviewLandscape(state: LivePlayerUiState) {
    Box(Modifier.fillMaxSize().background(Color(0xFF05070C))) {
        LivePlayerLandscape(state, LivePlayerActions(), video = { PreviewVideoBackdrop(it) })
    }
}

// ---------- 手机竖屏 ----------

@Preview(name = "竖屏 · 直播控制台", widthDp = 412, heightDp = 915, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPortraitLive() = PreviewPortrait(previewState(isLandscape = false))

@Preview(name = "竖屏 · 回看中", widthDp = 412, heightDp = 915, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPortraitReplay() = PreviewPortrait(previewState(replay = true, isLandscape = false))

@Preview(name = "竖屏 · 频道列表 sheet", widthDp = 412, heightDp = 915, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPortraitChannels() = PreviewPortrait(previewState(panel = LivePlayerPanel.CHANNELS, isLandscape = false))

@Preview(name = "竖屏 · 节目单 sheet", widthDp = 412, heightDp = 915, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPortraitEpg() = PreviewPortrait(previewState(panel = LivePlayerPanel.EPG, isLandscape = false))

@Preview(name = "竖屏 · 播放设置 sheet", widthDp = 412, heightDp = 915, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPortraitSettings() = PreviewPortrait(previewState(panel = LivePlayerPanel.SETTINGS, isLandscape = false))

// ---------- 电视 960×540dp ----------

@Preview(name = "TV · 直播叠加", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvLive() = PreviewLandscape(previewState())

@Preview(name = "TV · 回看中", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvReplay() = PreviewLandscape(previewState(replay = true))

@Preview(name = "TV · 已暂停", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvPaused() = PreviewLandscape(previewState(paused = true))

@Preview(name = "TV · 缓冲中", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvBuffering() = PreviewLandscape(previewState(buffering = true))

@Preview(name = "TV · 播放失败", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvError() = PreviewLandscape(previewState(error = "ERROR_CODE_IO_BAD_HTTP_STATUS"))

@Preview(name = "TV · 频道抽屉", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvChannels() = PreviewLandscape(previewState(panel = LivePlayerPanel.CHANNELS))

@Preview(name = "TV · 节目单抽屉", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvEpg() = PreviewLandscape(previewState(panel = LivePlayerPanel.EPG))

@Preview(name = "TV · 播放设置抽屉", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvSettings() = PreviewLandscape(previewState(panel = LivePlayerPanel.SETTINGS, replay = true))

@Preview(name = "TV · 数字键换台", widthDp = 960, heightDp = 540, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewTvNumber() = PreviewLandscape(previewState(numberBuffer = "05"))

// ---------- 手机全屏横屏（约 20:9） ----------

@Preview(name = "手机横屏 · 直播叠加", widthDp = 915, heightDp = 412, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPhoneLandscape() = PreviewLandscape(previewState(isLandscape = true))

@Preview(name = "手机横屏 · 节目单抽屉", widthDp = 915, heightDp = 412, showBackground = true, backgroundColor = 0xFF05070C)
@Composable
private fun PreviewPhoneLandscapeEpg() = PreviewLandscape(previewState(panel = LivePlayerPanel.EPG, isLandscape = true))
