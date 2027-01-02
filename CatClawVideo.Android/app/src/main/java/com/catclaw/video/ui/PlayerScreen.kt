@file:OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)

package com.catclaw.video.ui

import android.app.Activity
import android.app.PictureInPictureParams
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.media.AudioManager
import android.net.Uri
import android.os.SystemClock
import android.provider.OpenableColumns
import android.provider.Settings
import android.util.Rational
import android.view.LayoutInflater
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.AspectRatio
import androidx.compose.material.icons.filled.Audiotrack
import androidx.compose.material.icons.filled.Cast
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.FastForward
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PictureInPictureAlt
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.SkipPrevious
import androidx.compose.material.icons.filled.Speed
import androidx.compose.material.icons.filled.Subtitles
import androidx.compose.material.icons.filled.SubtitlesOff
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material.icons.filled.VideoLibrary
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.Tracks
import androidx.media3.common.VideoSize
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.MediaSource
import androidx.media3.exoplayer.source.MergingMediaSource
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.exoplayer.source.SingleSampleMediaSource
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.catclaw.video.MainActivity
import com.catclaw.video.R
import com.catclaw.video.app.AppContainer
import com.catclaw.video.app.MediaInfo
import com.catclaw.video.app.PlayerHandoff
import com.catclaw.video.data.danmaku.DanmakuApi
import com.catclaw.video.data.danmaku.DanmakuFilter
import com.catclaw.video.data.danmaku.DanmakuSource
import com.catclaw.video.data.device.DeviceProfile
import com.catclaw.video.data.dlna.DlnaCast
import com.catclaw.video.data.dlna.DlnaDevice
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.player.PlaybackRules
import com.catclaw.video.data.player.SubtitleDelay
import com.catclaw.video.data.player.ThirdPartyPlayer
import com.catclaw.video.data.player.TrackMatch
import com.catclaw.video.data.player.TrackMemory
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.provider.PlayUrlSniffer
import com.catclaw.video.data.provider.WebPlaybackResolver
import com.catclaw.video.ui.components.DanmakuSearchDialog
import com.catclaw.video.ui.components.DanmakuSettingsDialog
import com.catclaw.video.ui.components.DlnaCastDialog
import com.catclaw.video.ui.components.DotSliderThumb
import com.catclaw.video.ui.components.EpisodePickerSheet
import com.catclaw.video.ui.components.SubtitleSearchDialog
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlin.math.abs
import kotlin.math.roundToInt
import java.io.File
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** 画面比例循环顺序：适应 / 填充（裁切）/ 拉伸。 */
private val ResizeModes = listOf(
    AspectRatioFrameLayout.RESIZE_MODE_FIT,
    AspectRatioFrameLayout.RESIZE_MODE_ZOOM,
    AspectRatioFrameLayout.RESIZE_MODE_FILL,
)
private val ResizeLabels = listOf("适应", "填充", "拉伸")

/**
 * 横向拖动的时间量程：屏幕最左划到最右 = 1 分钟。
 *
 * <p>以前按 `dx / width * duration` 算，两小时的片子划一下就是一两小时，
 * 手指稍微一抖就飞过头。改成固定量程后，一次拖动最多 ±60 秒，
 * 400dp 宽的手机约等于 150ms/dp（滑 6~7dp ≈ 1 秒），长片也能停在想看的位置。</p>
 */
private const val SeekFullWidthMs = 60_000L

/** 可选倍速。 */
private val SpeedOptions = listOf(0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f)

/** 音轨 / 内嵌字幕轨选项。 */
private data class TrackOption(
    val group: Tracks.Group,
    val index: Int,
    val label: String,
    val selected: Boolean,
    /** 同类型中的组序号（音轨记忆用，0 起） */
    val groupOrdinal: Int = 0,
)

/**
 * 播放页。
 *
 * <p>业务逻辑（解析 / 嗅探 / 自动换线）沿用原实现；这一版把控制层换成自绘的，
 * 才能和手势共存：</p>
 * <ul>
 *   <li><b>控制层</b>：播放/暂停、进度条、倍速、画面比例、音轨/字幕、画中画、选集；</li>
 *   <li><b>手势</b>：单击显隐控制，双击暂停/继续，长按 2 倍速；
 *       左半屏上下拖调亮度，右半屏上下拖调音量，
 *       横向拖快进/快退（固定量程：整屏宽度 = 1 分钟，不随片长放大）；</li>
 *   <li><b>画中画</b>：进入 PiP 后隐藏自绘控制层。</li>
 * </ul>
 */
@Composable
fun PlayerScreen(
    container: AppContainer,
    item: VodItem,
    sourceList: List<VodPlaySource>,
    initialSourceIndex: Int,
    initialEpisodeIndex: Int,
    initialPositionMs: Long = 0L,
    /** 手机推送的直链：非空时跳过站点解析，直接起播。 */
    directUrl: String? = null,
    /** 从详情页打开：返回时优先把内置播放器连同解析结果交回详情内嵌预览。 */
    allowReturnToDetail: Boolean = false,
    onBack: () -> Unit,
    onCrossSource: (() -> Unit)? = null,
) {
    val scope = rememberCoroutineScope()
    val context = androidx.compose.ui.platform.LocalContext.current
    val audioManager = remember(context) {
        context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    }
    val activity = remember(context) { context.findActivity() }
    val inPip = MainActivity.inPip
    /** 影片级配置（倍速 / 画面比例 / 片头片尾 / 外挂字幕）的 key，所有集共用。 */
    val videoKey = "${item.sourceKey}#${item.id}"

    var sourceIndex by remember { mutableIntStateOf(initialSourceIndex.coerceAtLeast(0)) }
    var episodeIndex by remember { mutableIntStateOf(initialEpisodeIndex.coerceAtLeast(0)) }
    /** 换线（手动或自动）时递增，用来重新触发解析；换集靠 episodeIndex 自身变化。 */
    var lineEpoch by remember { mutableIntStateOf(0) }

    // 详情页内嵌播放器点「全屏」时，会把正在播的 ExoPlayer 连同解析结果交过来。
    // 这里在首帧就把它取走：不再解析线路、不重建播放器，画面与声音直接续上。
    val initialHandoff = remember {
        container.consumePlayerHandoff(item, initialSourceIndex, initialEpisodeIndex)
    }
    var playRequest by remember { mutableStateOf(initialHandoff?.request) }
    var resolving by remember { mutableStateOf(initialHandoff == null) }
    var error by remember { mutableStateOf<String?>(null) }
    var player by remember { mutableStateOf<ExoPlayer?>(null) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }
    var positionMs by remember { mutableLongStateOf(initialHandoff?.positionMs ?: 0L) }
    var durationMs by remember {
        mutableLongStateOf(initialHandoff?.player?.duration?.coerceAtLeast(0L) ?: 0L)
    }
    var triedSourceIndexes by remember { mutableStateOf(setOf(initialSourceIndex)) }
    var statusText by remember { mutableStateOf("") }
    // 原始弹幕与「按屏蔽词过滤后」的弹幕分开存：屏蔽词改了立即重算，不用重新拉接口
    var danmakuAllCues by remember {
        mutableStateOf<List<com.catclaw.video.data.danmaku.DanmakuSource.Cue>>(emptyList())
    }
    var danmakuRulesTick by remember { mutableIntStateOf(0) }
    val danmakuCues = remember(danmakuAllCues, danmakuRulesTick) {
        DanmakuFilter.filter(danmakuAllCues, Prefs.danmakuBlockWords(context))
    }
    var danmakuOn by remember { mutableStateOf(Prefs.danmaku(context)) }
    var playing by remember { mutableStateOf(initialHandoff?.playing ?: false) }
    var buffering by remember {
        mutableStateOf(initialHandoff?.player?.playbackState == Player.STATE_BUFFERING)
    }
    /** 当前视频是否竖屏（9:16 短剧）。null = 还没拿到画面尺寸，此时不改动屏幕方向。 */
    var videoPortrait by remember {
        val size = initialHandoff?.player?.videoSize
        mutableStateOf(size?.takeIf { it.width > 0 && it.height > 0 }?.let { it.height > it.width })
    }
    var showEpisodePicker by remember { mutableStateOf(false) }
    /** 只消费一次的续播起点；接管播放器时它已经在正确位置，不能再 seek。 */
    var pendingSeekMs by remember {
        mutableLongStateOf(if (initialHandoff != null) 0L else initialPositionMs)
    }
    /** 待接管的播放器：只在首轮建播放器时消费一次。 */
    var adoptedPlayer by remember { mutableStateOf(initialHandoff?.player) }
    /** 接管时的播放意图（缓冲中也为 true）；null = 本次不是接管。 */
    var adoptedPlayWhenReady by remember { mutableStateOf(initialHandoff?.playing) }
    /** 首轮跳过解析（接管路径已经带着解析结果）。 */
    var skipResolveOnce by remember { mutableStateOf(initialHandoff != null) }

    // ── 播放控制状态 ───────────────────────────────────────────
    // TVBox playerCfg：该影片记住上次的倍速与画面比例，新影片才用全局默认
    var playbackSpeed by remember {
        mutableFloatStateOf(Prefs.videoSpeed(context, videoKey) ?: Prefs.playbackSpeed(context))
    }
    var resizeIndex by remember {
        mutableIntStateOf(
            (Prefs.videoResizeMode(context, videoKey) ?: Prefs.resizeMode(context)).coerceIn(0, 2)
        )
    }
    /** 解码方式（TVBox playerCfg 的 ijk）：按影片记忆，默认跟随全局设置。 */
    var softwareDecode by remember {
        mutableStateOf(
            Prefs.videoSoftwareDecode(context, videoKey) ?: Prefs.softwareDecode(context)
        )
    }
    var audioTracks by remember { mutableStateOf<List<TrackOption>>(emptyList()) }
    var textTracks by remember { mutableStateOf<List<TrackOption>>(emptyList()) }
    var subtitlesEnabled by remember { mutableStateOf(false) }
    /** 字幕时间轴偏移，正值字幕延后显示。 */
    var subtitleDelayMs by remember { mutableIntStateOf(Prefs.subtitleDelayMs(context)) }
    /** 字幕字号倍率 / 底部留白 / 配色（可在字幕弹窗里实时调整，对齐 TVBox SubtitleDialog）。 */
    var subtitleScale by remember { mutableFloatStateOf(Prefs.subtitleScale(context)) }
    var subtitlePosition by remember { mutableFloatStateOf(Prefs.subtitlePosition(context)) }
    var subtitleStyle by remember { mutableIntStateOf(Prefs.subtitleStyle(context)) }

    var showSpeedDialog by remember { mutableStateOf(false) }
    var showTrackDialog by remember { mutableStateOf(false) }
    var showSubtitleSearch by remember { mutableStateOf(false) }
    var showDanmakuSettings by remember { mutableStateOf(false) }
    var showDanmakuSearch by remember { mutableStateOf(false) }
    var showCastDialog by remember { mutableStateOf(false) }
    var showPlayerDialog by remember { mutableStateOf(false) }

    /**
     * 播放器类型（TVBox 播放器按钮）：内置 Exo 或 MX / Reex / Kodi / VLC。
     * 优先用该影片上次的选择（TVBox playerCfg 的 pl），其次是站点 `playerType`，
     * 最后跟随设置里的默认播放器。
     */
    var playerType by remember {
        val siteType = container.sites.value
            .firstOrNull { it.key == item.sourceKey }?.playerType ?: -1
        mutableIntStateOf(
            ThirdPartyPlayer.normalize(
                Prefs.videoPlayerType(context, videoKey)
                    ?: if (siteType >= 0) siteType else Prefs.playerType(context)
            )
        )
    }
    /** 外部播放器模式下的居中提示；非空时覆盖在画面上。 */
    var externalNote by remember { mutableStateOf<String?>(null) }
    /** 最近一次已知播放位置：外部播放器期间内置 player 为空，切回时用它续播。 */
    var lastKnownPositionMs by remember { mutableLongStateOf(initialPositionMs) }

    /** 轨道记忆键（对齐 TVBox AudioTrackMemory 升级版）：按影片记，切集 / 换线都沿用。 */
    val filmMemoryKey = remember(item.sourceKey, item.id) {
        TrackMemory.filmKey(item.sourceKey, item.id)
    }

    // 弹幕样式（弹幕设置弹窗改完后实时回读）
    var danmakuFontScale by remember { mutableFloatStateOf(Prefs.danmakuFontScale(context)) }
    var danmakuOpacity by remember { mutableFloatStateOf(Prefs.danmakuOpacity(context)) }
    var danmakuDuration by remember { mutableFloatStateOf(Prefs.danmakuDuration(context)) }
    var danmakuScroll by remember { mutableStateOf(Prefs.danmakuShowScroll(context)) }
    var danmakuTop by remember { mutableStateOf(Prefs.danmakuShowTop(context)) }
    var danmakuBottom by remember { mutableStateOf(Prefs.danmakuShowBottom(context)) }

    fun reloadDanmakuStyle() {
        danmakuFontScale = Prefs.danmakuFontScale(context)
        danmakuOpacity = Prefs.danmakuOpacity(context)
        danmakuDuration = Prefs.danmakuDuration(context)
        danmakuScroll = Prefs.danmakuShowScroll(context)
        danmakuTop = Prefs.danmakuShowTop(context)
        danmakuBottom = Prefs.danmakuShowBottom(context)
        // 屏蔽词可能改了：触发过滤后的弹幕列表重算
        danmakuRulesTick++
    }

    // 外挂字幕：按影片记住用户选过的文件（SAF 持久授权）
    // 片头片尾跳过（TVBox 播放器配置的 st / et）：按影片记忆，所有集共用
    var skipStartMs by remember { mutableIntStateOf(Prefs.skipStartMs(context, videoKey)) }
    var skipEndMs by remember { mutableIntStateOf(Prefs.skipEndMs(context, videoKey)) }
    var skipEndFired by remember { mutableStateOf(false) }
    var showSkipDialog by remember { mutableStateOf(false) }
    LaunchedEffect(episodeIndex, lineEpoch) { skipEndFired = false }
    var externalSubtitleUri by remember {
        mutableStateOf(Prefs.subtitleUri(context, videoKey))
    }
    val subtitlePicker = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        runCatching {
            context.contentResolver.takePersistableUriPermission(
                uri, Intent.FLAG_GRANT_READ_URI_PERMISSION,
            )
        }
        // 换字幕会重建播放器，先记住当前位置
        val pos = player?.currentPosition ?: 0L
        if (pos > 0) pendingSeekMs = pos
        externalSubtitleUri = uri.toString()
        Prefs.setSubtitleUri(context, videoKey, uri.toString())
    }

    // ── 自绘控制层 ─────────────────────────────────────────────
    var controlsVisible by remember { mutableStateOf(true) }
    var controlsTick by remember { mutableIntStateOf(0) }
    var hudText by remember { mutableStateOf<String?>(null) }
    var scrubMs by remember { mutableLongStateOf(0L) }
    var scrubbing by remember { mutableStateOf(false) }
    var lastTapAt by remember { mutableLongStateOf(0L) }
    var lastTapX by remember { mutableFloatStateOf(0f) }
    var pendingTapJob by remember { mutableStateOf<Job?>(null) }
    /** 切后台前本来在播（含缓冲）才置 true；回到前台消费一次，主动暂停不恢复。 */
    var resumeOnReturn by remember { mutableStateOf(false) }
    /** 防止连续按返回触发两次退出 / 两次交接。 */
    var exitStarted by remember { mutableStateOf(false) }
    /** 播放器已交给返回后的详情预览：销毁时不能 release，否则预览画面会立刻中断。 */
    var handedOffBack by remember { mutableStateOf(false) }
    /** 当前挂在 player 上的监听器：交接 / 重建前摘掉，避免旧页面继续收播放回调。 */
    var activePlayerListener by remember { mutableStateOf<Player.Listener?>(null) }

    // 遥控器 / 键盘：焦点落在播放器根节点时，方向键直接控制播放
    val rootFocus = remember { FocusRequester() }
    val playFocus = remember { FocusRequester() }
    var rootFocused by remember { mutableStateOf(false) }

    fun showControls() {
        controlsVisible = true
        controlsTick++
    }

    /** 控制条出现后把焦点交给播放键，方向键才能继续在按钮间移动。 */
    fun focusControls() {
        showControls()
        scope.launch {
            delay(60)
            runCatching { playFocus.requestFocus() }
        }
    }

    fun togglePlayPause() {
        if (resolving || error != null) return
        val p = player ?: return
        if (p.isPlaying) p.pause() else p.play()
        showControls()
    }

    /** 遥控器左右键快退/快进 10 秒。 */
    fun seekBy(deltaMs: Long) {
        val p = player ?: return
        val total = p.duration.takeIf { it > 0 } ?: durationMs
        if (total <= 0) return
        val target = (p.currentPosition + deltaMs).coerceIn(0L, total)
        p.seekTo(target)
        positionMs = target
        showControls()
        hudText = if (deltaMs >= 0) "快进 ${deltaMs / 1000} 秒"
        else "快退 ${-deltaMs / 1000} 秒"
    }

    fun cycleResize() {
        resizeIndex = (resizeIndex + 1) % ResizeModes.size
        playerView?.resizeMode = ResizeModes[resizeIndex]
        // TVBox：画面比例写进该影片的 playerCfg（sc），不影响其他影片
        Prefs.setVideoResizeMode(context, videoKey, resizeIndex)
        hudText = "画面比例：${ResizeLabels[resizeIndex]}"
    }

    fun selectSpeed(speed: Float) {
        playbackSpeed = speed
        player?.setPlaybackSpeed(speed)
        // TVBox：倍速写进该影片的 playerCfg（sp）
        Prefs.setVideoSpeed(context, videoKey, speed)
        showSpeedDialog = false
        showControls()
    }

    fun applyAudio(option: TrackOption) {
        val p = player ?: return
        p.trackSelectionParameters = p.trackSelectionParameters.buildUpon()
            .setOverrideForType(
                TrackSelectionOverride(option.group.mediaTrackGroup, option.index)
            )
            .build()
    }

    fun selectAudio(option: TrackOption) {
        applyAudio(option)
        // 记住用户的选择：按影片记忆，下一集 / 换线自动沿用
        TrackMemory.save(
            context, filmMemoryKey, TrackMemory.KIND_AUDIO,
            option.label, option.groupOrdinal, option.index,
        )
    }

    fun applyText(option: TrackOption) {
        val p = player ?: return
        p.trackSelectionParameters = p.trackSelectionParameters.buildUpon()
            .setOverrideForType(
                TrackSelectionOverride(option.group.mediaTrackGroup, option.index)
            )
            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false)
            .build()
    }

    fun selectText(option: TrackOption) {
        applyText(option)
        TrackMemory.save(
            context, filmMemoryKey, TrackMemory.KIND_TEXT,
            option.label, option.groupOrdinal, option.index,
        )
    }

    fun applyDisableSubtitles() {
        val p = player ?: return
        p.trackSelectionParameters = p.trackSelectionParameters.buildUpon()
            .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true)
            .build()
    }

    fun disableSubtitles() {
        applyDisableSubtitles()
        // 明确关闭字幕也要记住，下一集不再自动冒出来
        TrackMemory.saveOff(context, filmMemoryKey, TrackMemory.KIND_TEXT)
    }

    fun toggleSubtitles() {
        if (subtitlesEnabled) {
            disableSubtitles()
        } else {
            textTracks.firstOrNull()?.let { selectText(it) } ?: run {
                val p = player ?: return
                p.trackSelectionParameters = p.trackSelectionParameters.buildUpon()
                    .setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false)
                    .build()
            }
        }
    }

    /** 字幕时间轴偏移（TVBox SUBTITLE_TIME_DELAY）：正值字幕延后显示。 */
    fun adjustSubtitleDelay(delta: Int) {
        val next = (subtitleDelayMs + delta).coerceIn(-30_000, 30_000)
        if (next == subtitleDelayMs) return
        subtitleDelayMs = next
        SubtitleDelay.setMs(next)
        Prefs.setSubtitleDelayMs(context, next)
    }

    /** 字幕字号：50% ~ 250%，步进 10%，立即生效并持久化。 */
    fun adjustSubtitleScale(delta: Float) {
        val next = (subtitleScale + delta).coerceIn(0.5f, 2.5f)
        subtitleScale = next
        Prefs.setSubtitleScale(context, next)
        applySubtitleStyle(playerView, next, subtitlePosition, subtitleStyle)
    }

    /** 字幕位置：0 ~ 80% 上移，步进 5%（TVBox 字幕上移/下移）。 */
    fun adjustSubtitlePosition(delta: Float) {
        val next = (subtitlePosition + delta).coerceIn(0f, 0.8f)
        subtitlePosition = next
        Prefs.setSubtitlePosition(context, next)
        applySubtitleStyle(playerView, subtitleScale, next, subtitleStyle)
    }

    /** 字幕样式一（白）/ 样式二（黄）。 */
    fun selectSubtitleStyle(index: Int) {
        subtitleStyle = index
        Prefs.setSubtitleStyle(context, index)
        applySubtitleStyle(playerView, subtitleScale, subtitlePosition, index)
    }

    /** 片头：把当前播放位置记为起播下限（对齐 TVBox 片头按钮，只在半程前有效）。 */
    fun markSkipStart() {
        if (durationMs <= 0 || positionMs >= durationMs / 2) return
        val value = positionMs.toInt()
        skipStartMs = value
        Prefs.setSkipStartMs(context, videoKey, value)
        hudText = "片头 ${formatTime(value.toLong())}"
    }

    fun clearSkipStart() {
        skipStartMs = 0
        Prefs.setSkipStartMs(context, videoKey, 0)
        hudText = "已清除片头"
    }

    /** 片尾：把「距离结尾的剩余时长」记为自动切下一集的阈值。 */
    fun markSkipEnd() {
        if (durationMs <= 0 || positionMs <= durationMs / 2) return
        val value = (durationMs - positionMs).toInt().coerceAtLeast(0)
        skipEndMs = value
        skipEndFired = false
        Prefs.setSkipEndMs(context, videoKey, value)
        hudText = "片尾 ${formatTime(value.toLong())}"
    }

    fun clearSkipEnd() {
        skipEndMs = 0
        Prefs.setSkipEndMs(context, videoKey, 0)
        hudText = "已清除片尾"
    }

    fun enterPip() {
        val act = activity ?: return
        if (!act.packageManager.hasSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE)) return
        val videoSize = player?.videoSize
        val ratio = if (videoSize != null && videoSize.width > 0 && videoSize.height > 0) {
            // PiP 只接受 1:2.39 ~ 2.39:1，超出范围会让 enterPictureInPictureMode 抛异常
            val raw = videoSize.width.toFloat() / videoSize.height
            val clamped = raw.coerceIn(1f / 2.39f, 2.39f)
            Rational((clamped * 1000).roundToInt(), 1000)
        } else {
            Rational(16, 9)
        }
        runCatching {
            act.enterPictureInPictureMode(
                PictureInPictureParams.Builder().setAspectRatio(ratio).build()
            )
        }
    }

    fun castTo(device: DlnaDevice) {
        val req = playRequest ?: return
        showCastDialog = false
        showControls()
        hudText = "正在投屏到 ${device.name}…"
        scope.launch {
            val result = runCatching {
                DlnaCast.cast(device, req.url, item.title).getOrThrow()
            }
            if (result.isSuccess) {
                player?.pause()
                hudText = "已投屏到 ${device.name}"
            } else {
                hudText = "投屏失败：${result.exceptionOrNull()?.message}"
            }
        }
    }

    val currentSource = sourceList.getOrNull(sourceIndex)
    val episode: VodEpisode? = currentSource?.episodes?.getOrNull(episodeIndex)
        ?: currentSource?.episodes?.firstOrNull()
    val episodeCount = currentSource?.episodes?.size ?: 0
    val previousEpisodeIndex = PlaybackRules.stepEpisode(episodeIndex, episodeCount, -1)
    val nextEpisodeIndex = PlaybackRules.stepEpisode(episodeIndex, episodeCount, 1)

    // 远程控制页 /media：把当前播放状态同步给容器
    LaunchedEffect(
        playRequest, positionMs, durationMs, playing, buffering,
        playbackSpeed, episodeIndex, sourceIndex,
    ) {
        container.updateMediaInfo(
            MediaInfo(
                title = item.title,
                artist = episode?.name.orEmpty(),
                artwork = item.cover.orEmpty(),
                url = playRequest?.url.orEmpty(),
                positionMs = positionMs,
                durationMs = durationMs,
                playing = playing,
                buffering = buffering,
                speed = playbackSpeed,
            )
        )
    }
    DisposableEffect(Unit) {
        onDispose { container.clearMediaInfo() }
    }

    // ── 全屏朝向 ────────────────────────────────────────────────
    // 电视/盒子：无论什么分辨率一律横屏；手机：横屏电影转横屏、竖屏短剧保持竖屏。
    // 视频尺寸要等渲染器就绪后才有，videoPortrait 为 null 时先不动屏幕方向。
    LaunchedEffect(videoPortrait) {
        val act = activity ?: return@LaunchedEffect
        val target = fullscreenOrientation(context, videoPortrait) ?: return@LaunchedEffect
        if (act.requestedOrientation != target) {
            act.requestedOrientation = target
        }
    }
    DisposableEffect(Unit) {
        onDispose {
            // 退出播放页恢复系统自动旋转，别把方向锁带出播放页
            activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
    }

    // 播放页全屏：状态栏和导航栏都收起（滑动可临时唤出）；退出后按横竖屏策略恢复
    DisposableEffect(Unit) {
        (activity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(true)
        onDispose {
            (activity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(false)
        }
    }

    /** 弹幕匹配用的集名：优先「第N集/话/期」或 EPxx；网盘文件名兜底用序号。 */
    fun danmakuEpisode(): String {
        val raw = episode?.name.orEmpty()
        Regex("""第\s*(\d+)\s*[集话期]""").find(raw)?.let {
            return "第${it.groupValues[1]}集"
        }
        Regex("""S\d{1,2}E(\d{1,3})""", RegexOption.IGNORE_CASE).find(raw)?.let {
            return "第${it.groupValues[1].toIntOrNull() ?: it.groupValues[1]}集"
        }
        Regex("""[Ee][Pp]?\s*(\d{1,4})""").find(raw)?.let {
            return "第${it.groupValues[1].toIntOrNull() ?: it.groupValues[1]}集"
        }
        return "第${episodeIndex + 1}集"
    }

    // onDispose 只会捕获首次组合时的局部变量；集名/线路名必须用 rememberUpdatedState
    // 才能在退出时写入正确的那一集（否则永远记成第一集）。
    val latestEpisodeName = androidx.compose.runtime.rememberUpdatedState(episode?.name)
    val latestSourceName = androidx.compose.runtime.rememberUpdatedState(currentSource?.name)

    fun saveProgress() {
        // 手机推送 / 本地文件没有站点归属，写进历史点开只会是「加载失败」
        if (item.sourceKey == "push" || item.sourceKey == "local") return
        val p = player ?: return
        val pos = p.currentPosition.coerceAtLeast(0)
        if (pos < 3_000) return
        runCatching {
            container.db.upsertHistory(
                item,
                latestSourceName.value,
                latestEpisodeName.value,
                pos,
                p.duration.coerceAtLeast(0),
                keepMax = com.catclaw.video.data.prefs.Prefs.historyLimit(context),
                mergeSameName = com.catclaw.video.data.prefs.Prefs.historyMerge(context),
            )
        }
    }

    /** 切集/换线后立即把「新集 + 0 进度」写进历史，不等下一次播放进度回调。 */
    fun saveEpisodeHistory(targetEpisode: Int, targetSource: Int = sourceIndex) {
        if (item.sourceKey == "push" || item.sourceKey == "local") return
        val src = sourceList.getOrNull(targetSource) ?: return
        val ep = src.episodes.getOrNull(targetEpisode) ?: return
        val name = ep.name.trim().ifEmpty { "第${targetEpisode + 1}集" }
        runCatching {
            container.db.upsertHistory(
                item,
                src.name,
                name,
                0L,
                0L,
                keepMax = com.catclaw.video.data.prefs.Prefs.historyLimit(context),
                mergeSameName = com.catclaw.video.data.prefs.Prefs.historyMerge(context),
            )
        }
    }

    /** 手动上一集 / 下一集：先落旧集进度，再换同线路相邻集；到边界时按钮已禁用。 */
    fun switchEpisode(delta: Int) {
        val episodes = sourceList.getOrNull(sourceIndex)?.episodes.orEmpty()
        val target = PlaybackRules.stepEpisode(episodeIndex, episodes.size, delta) ?: return
        saveProgress()
        pendingSeekMs = 0L
        episodeIndex = target
        saveEpisodeHistory(target)
        showControls()
        val targetName = episodes.getOrNull(target)?.name?.trim().orEmpty()
        hudText = buildString {
            append(if (delta < 0) "上一集" else "下一集")
            if (targetName.isNotEmpty()) append(" · ").append(targetName)
        }
    }

    /**
     * 退出全屏：若是在详情页打开、预览已开启且内置播放器正持有可延续的画面
     * （播放/暂停/缓冲中，未结束未出错），就把同一个 ExoPlayer + 解析结果原样交回；
     * 详情内嵌预览直接接管，不再解析、不再 seek、不再重建。其余情况按原逻辑释放退出。
     */
    fun exitPlayer() {
        if (exitStarted) return
        exitStarted = true
        val p = player
        val req = playRequest
        val handBack = p != null &&
            req != null &&
            PlaybackRules.shouldHandBackPlayer(
                allowReturnToDetail = allowReturnToDetail,
                previewEnabled = Prefs.showPreview(context),
                internalPlayer = playerType == ThirdPartyPlayer.INTERNAL,
                resolving = resolving,
                error = error,
                playbackState = p.playbackState,
            )
        if (handBack) {
            saveProgress()
            val position = p.currentPosition.coerceAtLeast(0L)
            // 一个 ExoPlayer 只有一块 Surface：先解绑旧 PlayerView，交回后由详情预览重新接上。
            playerView?.player = null
            activePlayerListener?.let { listener -> runCatching { p.removeListener(listener) } }
            activePlayerListener = null
            container.offerPlayerReturn(
                PlayerHandoff(
                    player = p,
                    request = req,
                    sourceKey = item.sourceKey,
                    itemId = item.id,
                    sourceIndex = sourceIndex,
                    episodeIndex = episodeIndex,
                    positionMs = position,
                    playing = p.playWhenReady,
                    resizeMode = ResizeModes[resizeIndex],
                )
            )
            handedOffBack = true
        }
        onBack()
    }

    /**
     * 切换播放器（TVBox 播放器按钮）：内置 Exo 与 MX / Reex / Kodi / VLC 之间切换。
     * 外部播放器由 [ThirdPartyPlayer] 拉起，切换时先保存进度并释放内置播放器。
     * 选择按影片记忆（TVBox playerCfg 的 pl），默认值在设置页修改。
     */
    fun selectPlayer(type: Int) {
        val next = ThirdPartyPlayer.normalize(type)
        showPlayerDialog = false
        if (next == playerType) return
        val pos = player?.currentPosition ?: 0L
        if (pos > 0) {
            lastKnownPositionMs = pos
            // 切外部播放器前落一次观看记录，退出应用后仍可续播
            saveProgress()
        }
        val resume = if (pos > 0) pos else lastKnownPositionMs
        if (resume > 0) pendingSeekMs = resume
        player?.release()
        player = null
        playerView?.player = null
        externalNote = null
        playerType = next
        Prefs.setVideoPlayerType(context, videoKey, next)
        showControls()
    }

    /** 解码方式按影片记忆：切换后重建内置播放器，从当前位置继续。 */
    fun selectDecode(soft: Boolean) {
        if (soft == softwareDecode) return
        val pos = player?.currentPosition ?: 0L
        if (pos > 0) pendingSeekMs = pos
        softwareDecode = soft
        Prefs.setVideoSoftwareDecode(context, videoKey, soft)
        showControls()
    }

    // 控制层自动隐藏：播放中 4s 无操作后收起；暂停时保持常显。
    // 焦点已经移到控制按钮上时不再自动收起，否则遥控器还没选完就消失了。
    LaunchedEffect(
        controlsVisible, controlsTick, playing, rootFocused,
        showSpeedDialog, showTrackDialog, showEpisodePicker, showDanmakuSettings, showCastDialog,
        showPlayerDialog, showSkipDialog,
    ) {
        if (controlsVisible && playing && rootFocused && !showSpeedDialog && !showTrackDialog &&
            !showEpisodePicker && !showDanmakuSettings && !showCastDialog && !showPlayerDialog &&
            !showSkipDialog
        ) {
            delay(4000)
            controlsVisible = false
        }
    }

    // 画面比例这类一次性的提示，显示一会儿自动消失
    LaunchedEffect(hudText) {
        if (hudText != null) {
            delay(1500)
            hudText = null
        }
    }

    // 画中画里不需要自绘控制层
    LaunchedEffect(inPip) {
        if (inPip) controlsVisible = false
    }

    // 进入播放页先拿到焦点；控制层收起后把焦点还给根节点，
    // 否则焦点会停在一个已经隐藏的按钮上，方向键全部失效。
    LaunchedEffect(Unit) {
        runCatching { rootFocus.requestFocus() }
    }
    LaunchedEffect(controlsVisible) {
        if (!controlsVisible) runCatching { rootFocus.requestFocus() }
    }

    // 遥控器返回：控制层开着时先收起；再按一次退出，并优先把当前播放器交回详情预览。
    BackHandler(enabled = !inPip) {
        if (controlsVisible) controlsVisible = false else exitPlayer()
    }

    fun nextUntried(from: Int): Int? =
        sourceList.indices.firstOrNull { idx -> idx != from && idx !in triedSourceIndexes }

    /**
     * 网页播放页 → 真直链。
     *
     * <p>解析接口 → 静态嗅探 → WebView 网页解析，统一由 [WebPlaybackResolver] 处理。</p>
     */
    suspend fun resolveWebPage(reqIn: PlayRequest): PlayRequest =
        WebPlaybackResolver.resolve(context, reqIn, container.parseRules) { statusText = it }

    suspend fun resolveAndPrepare(autoSwitch: Boolean, resetTried: Boolean = true): Boolean {
        resolving = true
        error = null
        statusText = ""
        player?.pause()

        // 手机推送的直链：没有站点可解析，必要时嗅探网页里的视频地址
        val direct = directUrl?.trim().orEmpty()
        if (direct.isNotEmpty()) {
            try {
                var req = PlayRequest(title = item.title, url = direct)
                if (PlayUrlSniffer.looksLikeWebPage(req.url)) {
                    req = resolveWebPage(req)
                }
                playRequest = req
                resolving = false
                return true
            } catch (t: Throwable) {
                error = t.message ?: t.javaClass.simpleName
                resolving = false
                return false
            }
        }

        if (resetTried) triedSourceIndexes = setOf(sourceIndex)
        val site = container.sites.value.firstOrNull { it.key == item.sourceKey }
        if (site == null) {
            error = "找不到该条目所属的站点"
            resolving = false
            return false
        }
        var idx = sourceIndex
        while (true) {
            val src = sourceList.getOrNull(idx)
            val ep = src?.episodes?.getOrNull(episodeIndex) ?: src?.episodes?.firstOrNull()
            if (src == null || ep == null) break
            try {
                var req = container.repo.resolvePlayUrl(site, item, ep)

                // 网页型地址：先走订阅解析接口，再退回页面嗅探
                if (req.url.isNotBlank() && PlayUrlSniffer.looksLikeWebPage(req.url)) {
                    req = resolveWebPage(req)
                }
                sourceIndex = idx
                triedSourceIndexes = triedSourceIndexes + idx
                playRequest = req
                resolving = false
                return true
            } catch (t: Throwable) {
                val msg = t.message ?: t.javaClass.simpleName
                val next = nextUntried(idx)
                if (autoSwitch && next != null) {
                    statusText = "线路「${src.name}」不可用（$msg），正在换线…"
                    idx = next
                    triedSourceIndexes = triedSourceIndexes + next
                    delay(600)
                    continue
                }
                error = msg
                resolving = false
                return false
            }
        }
        error = "所有线路都不可用"
        resolving = false
        return false
    }

    LaunchedEffect(item.id, episodeIndex, lineEpoch) {
        // 接管详情页播放器：解析结果已经拿到，不能再解析一次（那会换来另一个播放器、重新缓冲）
        if (skipResolveOnce) {
            skipResolveOnce = false
            return@LaunchedEffect
        }
        resolveAndPrepare(autoSwitch = Prefs.autoSwitch(context))
    }

    // 弹幕：优先订阅模板；取不到时走 TVBox 的弹幕接口（自定义 > 订阅 > 内置）
    LaunchedEffect(item.id, episode?.name) {
        val tpl = container.danmakuTemplate
        val epName = danmakuEpisode()
        // 订阅里指向 TVBox 本机代理的模板在本项目不可用，直接走弹幕接口
        val usableTpl = tpl?.takeIf {
            !it.contains("127.0.0.1") && !it.contains("localhost")
        }
        val loaded = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            var cues = if (!usableTpl.isNullOrBlank()) {
                runCatching { DanmakuSource.load(usableTpl, item.title, epName) }
                    .getOrDefault(emptyList())
            } else {
                emptyList()
            }
            if (cues.isEmpty() && DanmakuApi.canSearch(context, tpl)) {
                cues = runCatching {
                    DanmakuApi.search(context, item.title, epName, tpl)
                        ?.let { DanmakuSource.parseAny(it) }
                        .orEmpty()
                }.getOrDefault(emptyList())
            }
            cues
        }
        danmakuAllCues = loaded
        // 状态栏按屏蔽后的数量报（LaunchedEffect 闭包里的 danmakuCues 是旧值，这里直接算）
        val visible = DanmakuFilter.filter(loaded, Prefs.danmakuBlockWords(context))
        val blocked = loaded.size - visible.size
        if (visible.isNotEmpty()) {
            statusText = if (blocked > 0) "弹幕 ${visible.size} 条（屏蔽 $blocked）" else "弹幕 ${visible.size} 条"
        } else if (loaded.isNotEmpty()) {
            statusText = "弹幕全部被屏蔽词过滤（${loaded.size} 条）"
        }
    }

    // 建/重建 player（换集、换线、换外挂字幕、换播放器、换解码方式都会走这里）
    LaunchedEffect(playRequest, externalSubtitleUri, playerType, softwareDecode) {
        val req = playRequest ?: return@LaunchedEffect
        player?.let { old ->
            activePlayerListener?.let { listener -> runCatching { old.removeListener(listener) } }
        }
        activePlayerListener = null
        // 详情页交接过来的播放器：只在这里消费一次
        var adopted = adoptedPlayer
        val adoptedWantPlay = adoptedPlayWhenReady
        adoptedPlayer = null
        adoptedPlayWhenReady = null
        // 接管播放器只在「和常规起播等价」时才成立：
        // 外挂字幕拼在 MediaSource 上、软解换的是 RenderersFactory，两者都改了解码链，
        // 沿用旧实例会让设置静默失效 —— 这种情况释放掉，走下面常规重建 + seek 续播。
        if (adopted != null && (externalSubtitleUri != null || softwareDecode)) {
            runCatching { adopted.release() }
            adopted = null
            pendingSeekMs = initialPositionMs
        }
        if (playerType != ThirdPartyPlayer.INTERNAL) {
            // 外部播放器：内置播放器不建，交给第三方应用（TVBox `pl >= 10`）
            adopted?.release()
            player?.release()
            player = null
            playerView?.player = null
            playing = false
            buffering = false
            val resume = pendingSeekMs
            if (resume > 0) lastKnownPositionMs = resume
            pendingSeekMs = 0L
            val title = buildString {
                append(item.title)
                episode?.name?.takeIf { it.isNotBlank() }?.let { append(' ').append(it) }
            }
            val ok = ThirdPartyPlayer.launch(
                context = context,
                type = playerType,
                req = req,
                title = title,
                subtitle = externalSubtitleUri?.let { Uri.parse(it) },
                progressMs = resume,
            )
            externalNote = if (ok) {
                if (playerType == ThirdPartyPlayer.REMOTE) {
                    "已推送到 ${ThirdPartyPlayer.name(playerType)}"
                } else {
                    "已交给 ${ThirdPartyPlayer.name(playerType)} 播放"
                }
            } else {
                if (playerType == ThirdPartyPlayer.REMOTE) {
                    "推送失败：请先在设置里配置远程TVBox 设备"
                } else {
                    "调用 ${ThirdPartyPlayer.name(playerType)} 失败：未安装或被系统拒绝"
                }
            }
            return@LaunchedEffect
        }
        externalNote = null
        player?.release()
        // 接管路径不重建播放器：同一条流继续播，避免「黑一下再从头缓冲」
        val p = adopted ?: buildPlayer(req, externalSubtitleUri, softwareDecode)
        player = p
        playerView?.player = p
        playerView?.resizeMode = ResizeModes[resizeIndex]
        p.setPlaybackSpeed(playbackSpeed)
        // 接管的播放器保持原来的播放意图：本来在播（哪怕还在缓冲）就继续，用户暂停的就别替人起播
        p.playWhenReady = adoptedWantPlay ?: true
        // 续播位置与片头跳过取较大值（TVBox getSavedProgress: max(history, st)）。
        // 接管时播放器已经在正确位置，不能被片头跳过再拉回去。
        val startAt =
            if (adopted != null) pendingSeekMs else maxOf(pendingSeekMs, skipStartMs.toLong())
        if (startAt > 0) {
            p.seekTo(startAt)
            pendingSeekMs = 0L
        }

        // 轨道记忆只恢复一次；换集 / 换线由新的 LaunchedEffect 重新开始
        var audioRestored = false
        var textRestored = false

        // 把记住的轨道映射回当前流的 TrackOption（标签对上才用，对不上返回 null）
        fun pickRemembered(options: List<TrackOption>, saved: TrackMemory.SavedTrack): TrackOption? {
            val hit = TrackMatch.pick(
                TrackMatch.Saved(saved.label, saved.groupOrdinal, saved.index),
                options.map { TrackMatch.Candidate(it.label, it.groupOrdinal, it.index) },
            ) ?: return null
            return options.firstOrNull {
                it.groupOrdinal == hit.groupOrdinal && it.index == hit.index
            }
        }

        val playerListener = object : Player.Listener {
            override fun onIsPlayingChanged(isPlaying: Boolean) {
                playing = isPlaying
            }

            override fun onVideoSizeChanged(videoSize: VideoSize) {
                // 拿到真实画面尺寸后再决定转屏（短剧 1080×1920 → 保持竖屏）
                if (videoSize.width > 0 && videoSize.height > 0) {
                    videoPortrait = videoSize.height > videoSize.width
                }
            }

            override fun onTracksChanged(tracks: Tracks) {
                audioTracks = collectTracks(tracks, C.TRACK_TYPE_AUDIO, "音轨")
                textTracks = collectTracks(tracks, C.TRACK_TYPE_TEXT, "字幕")
                subtitlesEnabled = textTracks.any { it.selected }
                // 沿用上一次手选的音轨（只有多音轨时才恢复；按影片记忆，切集 / 换线都生效）
                if (!audioRestored && audioTracks.size > 1) {
                    audioRestored = true
                    TrackMemory.load(context, filmMemoryKey, TrackMemory.KIND_AUDIO)
                        ?.takeIf { !it.off }
                        ?.let { saved -> pickRemembered(audioTracks, saved) }
                        ?.takeIf { !it.selected }
                        ?.let { applyAudio(it) }
                }
                // 字幕轨：上次手选的那条，或明确关了字幕 —— 同样按影片沿用
                if (!textRestored && textTracks.isNotEmpty()) {
                    textRestored = true
                    TrackMemory.load(context, filmMemoryKey, TrackMemory.KIND_TEXT)?.let { saved ->
                        if (saved.off) {
                            if (subtitlesEnabled) applyDisableSubtitles()
                        } else {
                            pickRemembered(textTracks, saved)
                                ?.takeIf { !it.selected || !subtitlesEnabled }
                                ?.let { applyText(it) }
                        }
                    }
                }
            }

            override fun onPlayerError(e: PlaybackException) {
                // 起播阶段失败最有价值；已播超过 15s 多半是网络抖动，不再连环换线
                val playedLong = p.currentPosition > 15_000
                val next = nextUntried(sourceIndex)
                if (!playedLong && next != null && Prefs.autoSwitch(context)) {
                    scope.launch {
                        statusText = "播放失败（${e.errorCodeName}），正在换线…"
                        sourceIndex = next
                        triedSourceIndexes = triedSourceIndexes + next
                        delay(500)
                        // 不重置已试列表：否则会绕回刚失败的线路
                        resolveAndPrepare(autoSwitch = true, resetTried = false)
                    }
                } else {
                    error = "播放失败：${e.errorCodeName} ${e.message ?: ""}".trim()
                }
            }

            override fun onPlaybackStateChanged(state: Int) {
                buffering = state == Player.STATE_BUFFERING
                if (state == Player.STATE_READY) {
                    durationMs = p.duration.coerceAtLeast(0)
                    error = null
                }
                if (state == Player.STATE_ENDED && Prefs.autoNext(context)) {
                    val count = sourceList.getOrNull(sourceIndex)?.episodes?.size ?: 0
                    if (episodeIndex + 1 < count) {
                        pendingSeekMs = 0L
                        episodeIndex += 1
                    }
                }
            }
        }
        p.addListener(playerListener)
        activePlayerListener = playerListener

        if (adopted != null) {
            // 接管来的播放器已经在跑，监听器首帧未必派发全部状态：
            // 这里显式对齐一次，避免首帧显示 00:00 / 黑屏遮罩。
            playing = p.isPlaying
            buffering = p.playbackState == Player.STATE_BUFFERING
            positionMs = p.currentPosition.coerceAtLeast(0)
            durationMs = p.duration.coerceAtLeast(0)
            p.videoSize.takeIf { it.width > 0 && it.height > 0 }?.let {
                videoPortrait = it.height > it.width
            }
        }

        // 进度轮询：500ms 足够驱动弹幕与进度文本，又不至于耗电
        while (true) {
            delay(500)
            if (p.playbackState != Player.STATE_IDLE) {
                positionMs = p.currentPosition.coerceAtLeast(0)
                if (durationMs <= 0) durationMs = p.duration.coerceAtLeast(0)
            }
            // 片尾跳过：剩余不足设定值时直接进下一集（TVBox skipEnd）
            if (!skipEndFired && skipEndMs > 0 && positionMs > 0 && durationMs > 0 &&
                positionMs + skipEndMs >= durationMs
            ) {
                skipEndFired = true
                val count = sourceList.getOrNull(sourceIndex)?.episodes?.size ?: 0
                if (episodeIndex + 1 < count) {
                    pendingSeekMs = 0L
                    episodeIndex += 1
                }
            }
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            saveProgress()
            // 还没被接管就退出了（首帧前返回）：必须放掉，否则播放器留在后台继续出声
            adoptedPlayer?.release()
            adoptedPlayer = null
            if (!handedOffBack) {
                activePlayerListener?.let { listener ->
                    player?.let { old -> runCatching { old.removeListener(listener) } }
                }
                player?.release()
            }
            activePlayerListener = null
            player = null
        }
    }

    // 锁屏 / 切到后台立即暂停，避免后台继续出声；回来时只恢复「切走前本来在播」的播放器。
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        // 返回详情页时导航栈里的播放页也会收到 ON_STOP：播放器已经原样交回详情预览，
        // 这里绝不能再 pause。否则正在播的回来变暂停；暂停态本来就在交接里保留。
        if (handedOffBack) return@LifecycleEventEffect
        // 画中画仍在前台可见，不应按切后台暂停。
        if (inPip || activity?.isInPictureInPictureMode == true) return@LifecycleEventEffect
        val p = player
        resumeOnReturn = p != null &&
            PlaybackRules.shouldResumeOnReturn(p.playWhenReady, p.playbackState)
        p?.pause()
    }
    LifecycleEventEffect(Lifecycle.Event.ON_START) {
        val shouldResume = resumeOnReturn
        resumeOnReturn = false
        if (!shouldResume) return@LifecycleEventEffect
        val p = player ?: return@LifecycleEventEffect
        if (p.playbackState == Player.STATE_IDLE || p.playbackState == Player.STATE_ENDED) {
            return@LifecycleEventEffect
        }
        p.play()
        hudText = "已恢复播放"
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .focusRequester(rootFocus)
            .onFocusChanged { rootFocused = it.isFocused }
            .focusable()
            .onPreviewKeyEvent { event ->
                if (event.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false
                // 只有焦点在播放器根节点时才接管方向键；焦点在控制按钮上时交给 Compose 导航
                if (!rootFocused) return@onPreviewKeyEvent false
                when (event.key) {
                    Key.DirectionLeft -> {
                        seekBy(-10_000)
                        true
                    }
                    Key.DirectionRight -> {
                        seekBy(10_000)
                        true
                    }
                    Key.DirectionUp, Key.DirectionDown -> {
                        focusControls()
                        true
                    }
                    Key.DirectionCenter, Key.Enter, Key.Spacebar -> {
                        togglePlayPause()
                        true
                    }
                    Key.Back -> {
                        if (controlsVisible) {
                            controlsVisible = false
                            true
                        } else {
                            false
                        }
                    }
                    else -> false
                }
            },
    ) {
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { ctx ->
                createPlayerView(ctx).apply {
                    // 控制层由 Compose 自绘：原生控制器会和手势抢事件
                    useController = false
                    resizeMode = ResizeModes[resizeIndex]
                    keepScreenOn = true
                    // 不让原生 View 抢走遥控器焦点，方向键统一交给 Compose
                    isFocusable = false
                    applySubtitleStyle(this, subtitleScale, subtitlePosition, subtitleStyle)
                    playerView = this
                    player?.let { this.player = it }
                }
            },
            update = { view ->
                applySubtitleStyle(view, subtitleScale, subtitlePosition, subtitleStyle)
            },
        )

        DanmakuLayer(
            positionMs = positionMs,
            cues = danmakuCues,
            enabled = danmakuOn,
            playing = playing,
            fontScale = danmakuFontScale,
            opacity = danmakuOpacity,
            durationSec = danmakuDuration,
            showScroll = danmakuScroll,
            showTop = danmakuTop,
            showBottom = danmakuBottom,
            modifier = Modifier.fillMaxSize(),
        )

        // 手势层：放在控制层下面，空白区的手势不会打到按钮
        if (!inPip) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .pointerInput(Unit) {
                        val width = size.width.toFloat().coerceAtLeast(1f)
                        val height = size.height.toFloat().coerceAtLeast(1f)
                        val maxVolume = audioManager.getStreamMaxVolume(AudioManager.STREAM_MUSIC)

                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            val startPos = down.position
                            val startTime = SystemClock.uptimeMillis()
                            var dragAxis = 0 // 1 横向 seek，2 纵向亮度/音量
                            var longPressActive = false
                            var consumed = false
                            var finished = false

                            var seekStartMs = 0L
                            var seekTargetMs = 0L
                            var startVolume = 0
                            var startBrightness = 0f
                            var volumeSide = false

                            while (!finished) {
                                val remaining =
                                    viewConfiguration.longPressTimeoutMillis -
                                        (SystemClock.uptimeMillis() - startTime)
                                val event = if (dragAxis == 0 && !longPressActive && remaining > 0) {
                                    withTimeoutOrNull(remaining) { awaitPointerEvent() }
                                } else {
                                    awaitPointerEvent()
                                }

                                // 超时仍未抬起 = 长按：临时 2 倍速
                                if (event == null) {
                                    longPressActive = true
                                    consumed = true
                                    player?.setPlaybackSpeed(2f)
                                    hudText = "2.0x 快进中"
                                    continue
                                }

                                val change = event.changes.firstOrNull { it.id == down.id }
                                if (change == null) {
                                    finished = true
                                    break
                                }

                                if (!change.pressed) {
                                    finished = true
                                    if (longPressActive) {
                                        player?.setPlaybackSpeed(playbackSpeed)
                                    } else if (dragAxis == 1) {
                                        if (durationMs > 0) {
                                            player?.seekTo(seekTargetMs)
                                            positionMs = seekTargetMs
                                        }
                                    } else if (dragAxis == 0) {
                                        // 单击 / 双击
                                        val now = SystemClock.uptimeMillis()
                                        if (now - lastTapAt < 320 && abs(startPos.x - lastTapX) < 140f) {
                                            pendingTapJob?.cancel()
                                            lastTapAt = 0L
                                            togglePlayPause()
                                        } else {
                                            lastTapAt = now
                                            lastTapX = startPos.x
                                            pendingTapJob?.cancel()
                                            pendingTapJob = scope.launch {
                                                delay(320)
                                                controlsVisible = !controlsVisible
                                                if (controlsVisible) controlsTick++
                                            }
                                        }
                                    }
                                    hudText = null
                                    break
                                }

                                val dx = change.position.x - startPos.x
                                val dy = change.position.y - startPos.y

                                if (dragAxis == 0) {
                                    if (abs(dx) > viewConfiguration.touchSlop ||
                                        abs(dy) > viewConfiguration.touchSlop
                                    ) {
                                        dragAxis = if (abs(dx) > abs(dy)) 1 else 2
                                        consumed = true
                                        if (dragAxis == 1) {
                                            seekStartMs = player?.currentPosition ?: 0L
                                            seekTargetMs = seekStartMs
                                        } else {
                                            volumeSide = startPos.x >= width / 2
                                            startVolume =
                                                audioManager.getStreamVolume(AudioManager.STREAM_MUSIC)
                                            startBrightness = currentBrightness(context, activity)
                                        }
                                    }
                                }

                                if (dragAxis == 1) {
                                    if (durationMs > 0) {
                                        // 固定量程：整屏宽度只对应 1 分钟，不再按片长比例放大
                                        val deltaMs = (dx / width * SeekFullWidthMs).toLong()
                                        seekTargetMs = (seekStartMs + deltaMs)
                                            .coerceIn(0L, durationMs)
                                        val diff = (seekTargetMs - seekStartMs) / 1000
                                        hudText = buildString {
                                            append(formatTime(seekTargetMs))
                                            append(" / ")
                                            append(formatTime(durationMs))
                                            if (diff != 0L) {
                                                append("  ")
                                                if (diff > 0) append("+") else append("-")
                                                append(abs(diff))
                                                append("s")
                                            }
                                        }
                                    }
                                } else if (dragAxis == 2) {
                                    // 向上拖为增大：dy 为负时增加
                                    val delta = -dy / height
                                    if (volumeSide) {
                                        val newVolume = (startVolume + delta * maxVolume)
                                            .roundToInt()
                                            .coerceIn(0, maxVolume)
                                        runCatching {
                                            audioManager.setStreamVolume(
                                                AudioManager.STREAM_MUSIC, newVolume, 0,
                                            )
                                        }
                                        val percent = if (maxVolume > 0) {
                                            (newVolume * 100f / maxVolume).roundToInt()
                                        } else 0
                                        hudText = "音量 $percent%"
                                    } else {
                                        val newBrightness =
                                            (startBrightness + delta).coerceIn(0.02f, 1f)
                                        applyBrightness(activity, newBrightness)
                                        hudText = "亮度 ${(newBrightness * 100).roundToInt()}%"
                                    }
                                }

                                if (consumed) change.consume()
                            }

                            if (longPressActive) player?.setPlaybackSpeed(playbackSpeed)
                        }
                    },
            )
        }

        // ── 外部播放器提示 ─────────────────────────────────────
        externalNote?.let { note ->
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black),
                contentAlignment = Alignment.Center,
            ) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(
                        Icons.AutoMirrored.Filled.OpenInNew,
                        contentDescription = null,
                        tint = Color.White.copy(alpha = 0.7f),
                        modifier = Modifier.size(40.dp),
                    )
                    Spacer(Modifier.height(Space.md))
                    Text(
                        text = note,
                        style = MaterialTheme.typography.bodyLarge,
                        color = Color.White,
                    )
                    Spacer(Modifier.height(Space.sm))
                    TextButton(
                        onClick = { selectPlayer(ThirdPartyPlayer.INTERNAL) },
                    ) {
                        Text(
                            "切回内置播放器",
                            color = CatClaw.colors.brand,
                            style = MaterialTheme.typography.labelLarge,
                        )
                    }
                }
            }
        }

        // ── 顶部控制 ───────────────────────────────────────────
        if (controlsVisible && !inPip) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(
                        Brush.verticalGradient(
                            listOf(Color.Black.copy(alpha = 0.82f), Color.Transparent),
                        )
                    )
                    .statusBarsPadding()
                    .pointerInput(Unit) { detectTapGestures { } }
                    .padding(horizontal = Space.xs, vertical = Space.xs),
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconButton(
                        onClick = { exitPlayer() },
                        modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Filled.ArrowBack,
                            contentDescription = "返回",
                            tint = Color.White,
                        )
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = item.title,
                            style = MaterialTheme.typography.titleSmall,
                            color = Color.White,
                            maxLines = 1,
                        )
                        Text(
                            text = buildString {
                                episode?.name?.takeIf { it.isNotBlank() }?.let { append(it) }
                                currentSource?.name?.takeIf { it.isNotBlank() }?.let {
                                    if (isNotEmpty()) append(" · ")
                                    append(it)
                                }
                                if (durationMs > 0) {
                                    if (isNotEmpty()) append(" · ")
                                    append(formatTime(positionMs)).append(" / ")
                                        .append(formatTime(durationMs))
                                }
                                if (statusText.isNotEmpty()) append(" · ").append(statusText)
                                if (playerType != ThirdPartyPlayer.INTERNAL) {
                                    if (isNotEmpty()) append(" · ")
                                    append(ThirdPartyPlayer.name(playerType))
                                }
                            },
                            style = MaterialTheme.typography.labelSmall,
                            color = Color.White.copy(alpha = 0.72f),
                            maxLines = 2,
                        )
                    }
                    if (danmakuCues.isNotEmpty()) {
                        IconButton(
                            onClick = {
                                showDanmakuSettings = true
                                showControls()
                            },
                            modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                        ) {
                            Icon(
                                Icons.Default.Tune,
                                contentDescription = "弹幕设置",
                                tint = Color.White,
                            )
                        }
                        IconButton(
                            onClick = {
                                danmakuOn = !danmakuOn
                                Prefs.setDanmaku(context, danmakuOn)
                            },
                            modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                        ) {
                            Icon(
                                imageVector = if (danmakuOn) Icons.Default.Subtitles
                                else Icons.Default.SubtitlesOff,
                                contentDescription = if (danmakuOn) "关闭弹幕" else "开启弹幕",
                                tint = if (danmakuOn) CatClaw.colors.brand
                                else Color.White.copy(alpha = 0.6f),
                            )
                        }
                    }
                    IconButton(
                        onClick = {
                            showPlayerDialog = true
                            showControls()
                        },
                        modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                    ) {
                        Icon(
                            Icons.AutoMirrored.Filled.OpenInNew,
                            contentDescription = "切换播放器，当前 ${ThirdPartyPlayer.name(playerType)}",
                            tint = if (playerType != ThirdPartyPlayer.INTERNAL) CatClaw.colors.brand
                            else Color.White,
                        )
                    }
                    if (activity?.packageManager?.hasSystemFeature(
                            PackageManager.FEATURE_PICTURE_IN_PICTURE
                        ) == true
                    ) {
                        IconButton(
                            onClick = { enterPip() },
                            modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                        ) {
                            Icon(
                                Icons.Default.PictureInPictureAlt,
                                contentDescription = "画中画",
                                tint = Color.White,
                            )
                        }
                    }
                    IconButton(
                        onClick = {
                            showSkipDialog = true
                            showControls()
                        },
                        modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                    ) {
                        Icon(
                            Icons.Default.FastForward,
                            contentDescription = "跳过片头片尾",
                            tint = if (skipStartMs > 0 || skipEndMs > 0) CatClaw.colors.brand
                            else Color.White,
                        )
                    }
                    IconButton(
                        onClick = { showEpisodePicker = true },
                        modifier = Modifier.focusRing(RoundedCornerShape(Radius.pill)),
                    ) {
                        Icon(
                            Icons.Default.VideoLibrary,
                            contentDescription = "选集",
                            tint = Color.White,
                        )
                    }
                }
            }
        }

        // ── 底部控制 ───────────────────────────────────────────
        if (controlsVisible && !inPip) {
            Column(
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .background(
                        Brush.verticalGradient(
                            listOf(Color.Transparent, Color.Black.copy(alpha = 0.88f)),
                        )
                    )
                    .navigationBarsPadding()
                    .pointerInput(Unit) { detectTapGestures { } }
                    .padding(horizontal = Space.md, vertical = Space.sm),
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = formatTime(if (scrubbing) scrubMs else positionMs),
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White.copy(alpha = 0.85f),
                    )
                    Slider(
                        value = (if (scrubbing) scrubMs else positionMs)
                            .toFloat()
                            .coerceIn(0f, durationMs.coerceAtLeast(1L).toFloat()),
                        onValueChange = {
                            scrubbing = true
                            scrubMs = it.toLong()
                            showControls()
                        },
                        onValueChangeFinished = {
                            scrubbing = false
                            player?.seekTo(scrubMs)
                            positionMs = scrubMs
                        },
                        valueRange = 0f..durationMs.coerceAtLeast(1L).toFloat(),
                        modifier = Modifier
                            .weight(1f)
                            .padding(horizontal = Space.sm),
                        colors = SliderDefaults.colors(
                            thumbColor = CatClaw.colors.brand,
                            activeTrackColor = CatClaw.colors.brand,
                            inactiveTrackColor = Color.White.copy(alpha = 0.28f),
                        ),
                        thumb = { DotSliderThumb(color = CatClaw.colors.brand) },
                    )
                    Text(
                        text = formatTime(durationMs),
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White.copy(alpha = 0.85f),
                    )
                }

                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(Space.xs),
                    verticalArrangement = Arrangement.spacedBy(Space.xs),
                    itemVerticalAlignment = Alignment.CenterVertically,
                ) {
                    val playbackReady = !resolving && error == null && playRequest != null
                    IconButton(
                        onClick = { if (playbackReady) togglePlayPause() },
                        enabled = playbackReady,
                        modifier = Modifier
                            .focusRequester(playFocus)
                            .focusRing(RoundedCornerShape(Radius.pill)),
                    ) {
                        Icon(
                            imageVector = if (playing) Icons.Default.Pause
                            else Icons.Default.PlayArrow,
                            contentDescription = if (playing) "暂停" else "播放",
                            tint = if (playbackReady) Color.White else Color.White.copy(alpha = 0.35f),
                        )
                    }
                    if (episodeCount > 1) {
                        ControlChip(
                            icon = Icons.Default.SkipPrevious,
                            text = "上一集",
                            enabled = previousEpisodeIndex != null,
                            onClick = { switchEpisode(-1) },
                        )
                        ControlChip(
                            icon = Icons.Default.SkipNext,
                            text = "下一集",
                            enabled = nextEpisodeIndex != null,
                            onClick = { switchEpisode(1) },
                        )
                    }
                    ControlChip(
                        icon = Icons.Default.Speed,
                        text = formatSpeed(playbackSpeed),
                        onClick = {
                            showSpeedDialog = true
                            showControls()
                        },
                    )
                    ControlChip(
                        icon = Icons.Default.AspectRatio,
                        text = ResizeLabels[resizeIndex],
                        onClick = {
                            cycleResize()
                            showControls()
                        },
                    )
                    ControlChip(
                        icon = Icons.Default.Audiotrack,
                        text = if (externalSubtitleUri != null) "音轨/外挂字幕" else "音轨/字幕",
                        highlighted = externalSubtitleUri != null,
                        onClick = {
                            showTrackDialog = true
                            showControls()
                        },
                    )
                    if (textTracks.isNotEmpty()) {
                        ControlChip(
                            icon = if (subtitlesEnabled) Icons.Default.Subtitles
                            else Icons.Default.SubtitlesOff,
                            text = if (subtitlesEnabled) "字幕开" else "字幕关",
                            highlighted = subtitlesEnabled,
                            onClick = { toggleSubtitles() },
                        )
                    }
                    ControlChip(
                        icon = Icons.Default.Subtitles,
                        text = if (danmakuCues.isNotEmpty()) "弹幕 ${danmakuCues.size}" else "搜索弹幕",
                        highlighted = danmakuCues.isNotEmpty() && danmakuOn,
                        onClick = {
                            showDanmakuSearch = true
                            showControls()
                        },
                    )
                    ControlChip(
                        icon = Icons.Default.Cast,
                        text = "投屏",
                        onClick = {
                            showCastDialog = true
                            showControls()
                        },
                    )
                    ControlChip(
                        icon = Icons.Default.VideoLibrary,
                        text = "下载",
                        onClick = {
                            val req = playRequest
                            val url = req?.url.orEmpty()
                            val title = listOfNotNull(item.title, episode?.name).joinToString(" · ")
                            if (url.startsWith("http://", true) || url.startsWith("https://", true)) {
                                val ok = com.catclaw.video.data.offline.OfflineDownloadManager.enqueue(
                                    context, title, url, "video/*",
                                )
                                android.widget.Toast.makeText(
                                    context,
                                    if (ok) "已加入离线下载队列（设置 → 离线下载）" else "当前地址无法离线下载",
                                    android.widget.Toast.LENGTH_SHORT,
                                ).show()
                            } else {
                                android.widget.Toast.makeText(context, "当前地址无法离线下载", android.widget.Toast.LENGTH_SHORT).show()
                            }
                            showControls()
                        },
                    )
                }
            }
        }

        // ── 手势提示 / 缓冲 ─────────────────────────────────────
        hudText?.let { text ->
            Box(
                modifier = Modifier
                    .align(Alignment.Center)
                    .clip(RoundedCornerShape(Radius.md))
                    .background(Color.Black.copy(alpha = 0.72f))
                    .padding(horizontal = Space.lg, vertical = Space.md),
            ) {
                Text(
                    text = text,
                    style = MaterialTheme.typography.bodyMedium,
                    color = Color.White,
                )
            }
        }

        if (buffering && !resolving && error == null) {
            Box(
                modifier = Modifier.align(Alignment.Center),
                contentAlignment = Alignment.Center,
            ) {
                CircularProgressIndicator(color = Color.White, modifier = Modifier.size(32.dp))
            }
        }

        if (resolving) {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    CircularProgressIndicator(color = Color.White)
                    Spacer(Modifier.height(Space.md))
                    Text(
                        text = statusText.ifBlank { "正在加载线路…" },
                        color = Color.White.copy(alpha = 0.85f),
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            }
        }

        error?.let { msg ->
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(CatClaw.colors.scrim.copy(alpha = 0.88f)),
                contentAlignment = Alignment.Center,
            ) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.padding(Space.xl),
                ) {
                    Text(
                        text = "无法播放",
                        style = MaterialTheme.typography.headlineSmall,
                        color = Color.White,
                    )
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = msg,
                        style = MaterialTheme.typography.bodySmall,
                        color = Color.White.copy(alpha = 0.8f),
                    )
                    if (sourceList.size > 1) {
                        Spacer(Modifier.height(Space.sm))
                        Text(
                            text = "已试过 ${triedSourceIndexes.size}/${sourceList.size} 条线路",
                            style = MaterialTheme.typography.labelSmall,
                            color = Color.White.copy(alpha = 0.6f),
                        )
                    }
                    Spacer(Modifier.height(Space.lg))
                    Row(horizontalArrangement = Arrangement.spacedBy(Space.sm)) {
                        androidx.compose.material3.Button(
                            onClick = {
                                scope.launch { resolveAndPrepare(autoSwitch = true) }
                            },
                            shape = RoundedCornerShape(Radius.md),
                        ) {
                            Text("重试", style = MaterialTheme.typography.labelLarge)
                        }
                        if (onCrossSource != null) {
                            androidx.compose.material3.OutlinedButton(
                                onClick = onCrossSource,
                                shape = RoundedCornerShape(Radius.md),
                            ) {
                                Text(
                                    "跨源搜索",
                                    color = Color.White,
                                    style = MaterialTheme.typography.labelLarge,
                                )
                            }
                        }
                        androidx.compose.material3.OutlinedButton(
                            onClick = { exitPlayer() },
                            shape = RoundedCornerShape(Radius.md),
                        ) {
                            Text(
                                "返回",
                                color = Color.White,
                                style = MaterialTheme.typography.labelLarge,
                            )
                        }
                        if (sourceList.size > 1) {
                            androidx.compose.material3.OutlinedButton(
                                onClick = {
                                    val next = sourceList.indices.firstOrNull { it != sourceIndex }
                                    if (next != null) {
                                        saveProgress()
                                        pendingSeekMs = 0L
                                        sourceIndex = next
                                        lineEpoch++
                                    }
                                },
                                shape = RoundedCornerShape(Radius.md),
                            ) {
                                Text(
                                    "换线",
                                    color = Color.White,
                                    style = MaterialTheme.typography.labelLarge,
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    if (showEpisodePicker) {
        EpisodePickerSheet(
            sources = sourceList,
            sourceIndex = sourceIndex,
            episodeIndex = episodeIndex,
            onPick = { newSource, newEpisode ->
                showEpisodePicker = false
                if (newSource != sourceIndex || newEpisode != episodeIndex) {
                    saveProgress()
                    pendingSeekMs = 0L
                    // 切线路/切集立刻进入等待态，避免旧画面停留一拍才出现转圈
                    resolving = true
                    statusText = ""
                    error = null
                    val lineChanged = newSource != sourceIndex
                    sourceIndex = newSource
                    episodeIndex = newEpisode
                    saveEpisodeHistory(newEpisode, newSource)
                    if (lineChanged) lineEpoch++
                }
            },
            onDismiss = { showEpisodePicker = false },
        )
    }

    if (showSpeedDialog) {
        AlertDialog(
            onDismissRequest = { showSpeedDialog = false },
            containerColor = CatClaw.colors.surface,
            title = { Text("播放倍速", color = CatClaw.colors.textPrimary) },
            text = {
                Column {
                    SpeedOptions.forEach { speed ->
                        DialogRow(
                            label = formatSpeed(speed),
                            selected = abs(playbackSpeed - speed) < 0.001f,
                            onClick = { selectSpeed(speed) },
                        )
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { showSpeedDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showPlayerDialog) {
        val entries = ThirdPartyPlayer.options(context)
        AlertDialog(
            onDismissRequest = { showPlayerDialog = false },
            containerColor = CatClaw.colors.surface,
            title = { Text("选择播放器", color = CatClaw.colors.textPrimary) },
            text = {
                Column {
                    entries.forEach { entry ->
                        DialogRow(
                            label = when {
                                entry.installed -> entry.name
                                entry.type == ThirdPartyPlayer.REMOTE -> "远程TVBox（未设置）"
                                else -> "${entry.name}（未安装）"
                            },
                            selected = entry.type == playerType,
                            onClick = {
                                if (entry.installed) selectPlayer(entry.type)
                            },
                        )
                    }
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "解码方式（内置播放器）",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    DialogRow(
                        label = "硬解（优先硬件解码器）",
                        selected = !softwareDecode,
                        onClick = { selectDecode(false) },
                    )
                    DialogRow(
                        label = "软解（兼容优先，发热更高）",
                        selected = softwareDecode,
                        onClick = { selectDecode(true) },
                    )
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "内置播放器支持弹幕、倍速与外挂字幕；外部播放器的进度由对方应用管理。远程TVBox 需先在设置里配置设备。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textSecondary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showPlayerDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showTrackDialog) {
        AlertDialog(
            onDismissRequest = { showTrackDialog = false },
            containerColor = CatClaw.colors.surface,
            title = { Text("音轨与字幕", color = CatClaw.colors.textPrimary) },
            text = {
                Column {
                    if (audioTracks.isNotEmpty()) {
                        Text(
                            text = "音轨",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.textTertiary,
                        )
                        audioTracks.forEach { option ->
                            DialogRow(
                                label = option.label,
                                selected = option.selected,
                                onClick = { selectAudio(option) },
                            )
                        }
                    }
                    if (textTracks.isNotEmpty()) {
                        Spacer(Modifier.height(Space.sm))
                        Text(
                            text = "字幕",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.textTertiary,
                        )
                        DialogRow(
                            label = "关闭字幕",
                            selected = !subtitlesEnabled,
                            onClick = { disableSubtitles() },
                        )
                        textTracks.forEach { option ->
                            DialogRow(
                                label = option.label,
                                selected = option.selected && subtitlesEnabled,
                                onClick = { selectText(option) },
                            )
                        }
                    } else {
                        Text(
                            text = "当前视频没有内嵌字幕轨",
                            style = MaterialTheme.typography.bodySmall,
                            color = CatClaw.colors.textSecondary,
                        )
                    }
                    Spacer(Modifier.height(Space.xs))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "字幕延迟",
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = if (subtitleDelayMs == 0) {
                                    "与视频同步"
                                } else {
                                    String.format("%+.1f 秒（正数延后）", subtitleDelayMs / 1000f)
                                },
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        TextButton(onClick = { adjustSubtitleDelay(-500) }) {
                            Text("−0.5s", color = CatClaw.colors.textPrimary)
                        }
                        TextButton(onClick = { adjustSubtitleDelay(500) }) {
                            Text("+0.5s", color = CatClaw.colors.textPrimary)
                        }
                        if (subtitleDelayMs != 0) {
                            TextButton(onClick = { adjustSubtitleDelay(-subtitleDelayMs) }) {
                                Text("归零", color = CatClaw.colors.brand)
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "字幕大小",
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = "${(subtitleScale * 100).roundToInt()}%",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        TextButton(onClick = { adjustSubtitleScale(-0.1f) }) {
                            Text("−10%", color = CatClaw.colors.textPrimary)
                        }
                        TextButton(onClick = { adjustSubtitleScale(0.1f) }) {
                            Text("+10%", color = CatClaw.colors.textPrimary)
                        }
                        if (abs(subtitleScale - 1f) > 0.001f) {
                            TextButton(onClick = { adjustSubtitleScale(1f - subtitleScale) }) {
                                Text("默认", color = CatClaw.colors.brand)
                            }
                        }
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "字幕位置",
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = "${(subtitlePosition * 100).roundToInt()}%（越大越靠上）",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        TextButton(onClick = { adjustSubtitlePosition(0.05f) }) {
                            Text("上移", color = CatClaw.colors.textPrimary)
                        }
                        TextButton(onClick = { adjustSubtitlePosition(-0.05f) }) {
                            Text("下移", color = CatClaw.colors.textPrimary)
                        }
                        if (subtitlePosition > 0f) {
                            TextButton(onClick = { adjustSubtitlePosition(-subtitlePosition) }) {
                                Text("复位", color = CatClaw.colors.brand)
                            }
                        }
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "字幕样式",
                                style = MaterialTheme.typography.bodyMedium,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = if (subtitleStyle == 1) "高亮（黄字黑边）" else "经典（白字黑边）",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textSecondary,
                            )
                        }
                        TextButton(onClick = { selectSubtitleStyle(0) }) {
                            Text(
                                "经典",
                                color = if (subtitleStyle == 0) CatClaw.colors.brand
                                else CatClaw.colors.textPrimary,
                            )
                        }
                        TextButton(onClick = { selectSubtitleStyle(1) }) {
                            Text(
                                "高亮",
                                color = if (subtitleStyle == 1) CatClaw.colors.brand
                                else CatClaw.colors.textPrimary,
                            )
                        }
                    }
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "外挂字幕",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    DialogRow(
                        label = externalSubtitleUri
                            ?.let { "已加载：${subtitleFileName(it)}" }
                            ?: "选择本地字幕文件（srt / ass / vtt）",
                        selected = false,
                        onClick = { subtitlePicker.launch(arrayOf("*/*")) },
                    )
                    if (externalSubtitleUri != null) {
                        DialogRow(
                            label = "移除当前外挂字幕",
                            selected = false,
                            onClick = {
                                val pos = player?.currentPosition ?: 0L
                                if (pos > 0) pendingSeekMs = pos
                                externalSubtitleUri = null
                                Prefs.setSubtitleUri(context, videoKey, null)
                            },
                        )
                    }
                    DialogRow(
                        label = "搜索在线字幕（assrt）",
                        selected = false,
                        onClick = {
                            showTrackDialog = false
                            showSubtitleSearch = true
                        },
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showTrackDialog = false }) {
                    Text("完成", color = CatClaw.colors.brand)
                }
            },
        )
    }

    if (showSkipDialog) {
        val canSetStart = durationMs > 0 && positionMs < durationMs / 2
        val canSetEnd = durationMs > 0 && positionMs > durationMs / 2
        AlertDialog(
            onDismissRequest = { showSkipDialog = false },
            containerColor = CatClaw.colors.surface,
            title = { Text("跳过片头片尾", color = CatClaw.colors.textPrimary) },
            text = {
                Column {
                    Text(
                        text = "当前 ${formatTime(positionMs)} / ${formatTime(durationMs)}",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "片头",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = if (skipStartMs > 0) "起播跳过 ${formatTime(skipStartMs.toLong())}"
                            else "未设置",
                            style = MaterialTheme.typography.bodyMedium,
                            color = CatClaw.colors.textPrimary,
                            modifier = Modifier.weight(1f),
                        )
                        TextButton(
                            onClick = { markSkipStart() },
                            enabled = canSetStart,
                        ) {
                            Text(
                                "设为当前",
                                color = if (canSetStart) CatClaw.colors.brand
                                else CatClaw.colors.textTertiary,
                            )
                        }
                        if (skipStartMs > 0) {
                            TextButton(onClick = { clearSkipStart() }) {
                                Text("清除", color = CatClaw.colors.textSecondary)
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "片尾",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = if (skipEndMs > 0) "剩余 ${formatTime(skipEndMs.toLong())} 自动下一集"
                            else "未设置",
                            style = MaterialTheme.typography.bodyMedium,
                            color = CatClaw.colors.textPrimary,
                            modifier = Modifier.weight(1f),
                        )
                        TextButton(
                            onClick = { markSkipEnd() },
                            enabled = canSetEnd,
                        ) {
                            Text(
                                "设为当前",
                                color = if (canSetEnd) CatClaw.colors.brand
                                else CatClaw.colors.textTertiary,
                            )
                        }
                        if (skipEndMs > 0) {
                            TextButton(onClick = { clearSkipEnd() }) {
                                Text("清除", color = CatClaw.colors.textSecondary)
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "片头在每次起播 / 换集时生效；片尾在剩余时间不足时自动切换下一集。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textSecondary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showSkipDialog = false }) {
                    Text("完成", color = CatClaw.colors.brand)
                }
            },
        )
    }

    if (showSubtitleSearch) {
        SubtitleSearchDialog(
            title = item.title,
            preferName = episode?.name ?: item.title,
            onDismiss = { showSubtitleSearch = false },
            onPick = { uri, _ ->
                val pos = player?.currentPosition ?: 0L
                if (pos > 0) pendingSeekMs = pos
                externalSubtitleUri = uri
                Prefs.setSubtitleUri(context, videoKey, uri)
                showSubtitleSearch = false
            },
        )
    }

    if (showDanmakuSearch) {
        DanmakuSearchDialog(
            context = context,
            title = item.title,
            episode = danmakuEpisode(),
            configTemplate = container.danmakuTemplate,
            onDismiss = { showDanmakuSearch = false },
            onPick = { content ->
                scope.launch {
                    val cues = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                        runCatching { DanmakuSource.parseAny(content) }.getOrDefault(emptyList())
                    }
                    if (cues.isNotEmpty()) {
                        danmakuAllCues = cues
                        danmakuRulesTick++
                        danmakuOn = true
                        Prefs.setDanmaku(context, true)
                        statusText = "弹幕 ${DanmakuFilter.filter(cues, Prefs.danmakuBlockWords(context)).size} 条"
                    }
                    showDanmakuSearch = false
                }
            },
        )
    }

    if (showDanmakuSettings) {
        DanmakuSettingsDialog(
            context = context,
            onDismiss = { showDanmakuSettings = false },
            onChange = { reloadDanmakuStyle() },
        )
    }

    if (showCastDialog) {
        DlnaCastDialog(
            onSelect = { castTo(it) },
            onDismiss = { showCastDialog = false },
        )
    }
}

/** 底部控制条上的胶囊按钮。 */
@Composable
private fun ControlChip(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    text: String,
    highlighted: Boolean = false,
    enabled: Boolean = true,
    onClick: () -> Unit,
) {
    val contentAlpha = if (enabled) 1f else 0.32f
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(Radius.pill))
            .background(Color.Black.copy(alpha = 0.42f))
            .border(
                1.dp,
                if (highlighted && enabled) CatClaw.colors.brand.copy(alpha = 0.8f)
                else Color.White.copy(alpha = 0.18f),
                RoundedCornerShape(Radius.pill),
            )
            .then(
                if (enabled) {
                    Modifier.focusRing(RoundedCornerShape(Radius.pill)).clickable(onClick = onClick)
                } else {
                    Modifier
                }
            )
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(
            icon,
            contentDescription = null,
            tint = if (highlighted && enabled) CatClaw.colors.brand else Color.White.copy(alpha = contentAlpha),
            modifier = Modifier.size(14.dp),
        )
        Spacer(Modifier.width(5.dp))
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = Color.White.copy(alpha = contentAlpha),
        )
    }
}

/** 倍速 / 音轨弹窗里的一行。 */
@Composable
private fun DialogRow(
    label: String,
    selected: Boolean,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .focusRing(RoundedCornerShape(Radius.sm), scaleOnFocus = false)
            .clickable(onClick = onClick)
            .padding(vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodyMedium,
            color = if (selected) CatClaw.colors.brand else CatClaw.colors.textPrimary,
            modifier = Modifier.weight(1f),
        )
        if (selected) {
            Icon(
                Icons.Default.Check,
                contentDescription = null,
                tint = CatClaw.colors.brand,
                modifier = Modifier.size(16.dp),
            )
        }
    }
}

/**
 * 应用字幕样式：字号倍率 + 底部留白 + 配色。
 *
 * <p>ExoPlayer 默认字幕字号比例是 0.0533（`SubtitleView.DEFAULT_TEXT_SIZE_FRACTION`），
 * 这里按倍率缩放；底部留白用 [PlayerView] 字幕视图的 fractional padding；
 * 样式对齐 TVBox 的字幕样式一（白字黑边）与样式二（黄字黑边）。</p>
 */
internal fun applySubtitleStyle(
    view: PlayerView?,
    scale: Float,
    position: Float,
    style: Int = 0,
) {
    val subtitleView = view?.subtitleView ?: return
    runCatching {
        subtitleView.setFractionalTextSize(0.0533f * scale.coerceIn(0.5f, 2.5f))
        subtitleView.setBottomPaddingFraction(position.coerceIn(0f, 0.8f))
        val fg = if (style == 1) android.graphics.Color.YELLOW else android.graphics.Color.WHITE
        subtitleView.setStyle(
            androidx.media3.ui.CaptionStyleCompat(
                fg,
                android.graphics.Color.TRANSPARENT,
                android.graphics.Color.TRANSPARENT,
                androidx.media3.ui.CaptionStyleCompat.EDGE_TYPE_OUTLINE,
                android.graphics.Color.BLACK,
                null,
            )
        )
    }
}

/** 从 Tracks 里提取某一类型的可选项。 */
private fun collectTracks(tracks: Tracks, type: Int, prefix: String): List<TrackOption> {
    val out = mutableListOf<TrackOption>()
    var groupOrdinal = 0
    tracks.groups.forEach { group ->
        if (group.type != type) return@forEach
        for (i in 0 until group.length) {
            val format = group.getTrackFormat(i)
            val label = format.label?.takeIf { it.isNotBlank() }
                ?: format.language?.takeIf { it.isNotBlank() }
                ?: "$prefix ${out.size + 1}"
            out.add(
                TrackOption(
                    group = group,
                    index = i,
                    label = label,
                    selected = group.isTrackSelected(i),
                    groupOrdinal = groupOrdinal,
                )
            )
        }
        groupOrdinal++
    }
    return out
}

private fun formatSpeed(speed: Float): String {
    val value = if (abs(speed - speed.roundToInt()) < 0.01f) {
        speed.roundToInt().toString()
    } else {
        "%.2f".format(speed).trimEnd('0').trimEnd('.')
    }
    return "${value}x"
}

/** 取窗口当前亮度；跟随系统时按系统亮度估算一个起点。 */
private fun currentBrightness(context: Context, activity: Activity?): Float {
    val windowValue = activity?.window?.attributes?.screenBrightness ?: -1f
    if (windowValue >= 0f) return windowValue
    val system = runCatching {
        Settings.System.getInt(
            context.contentResolver,
            Settings.System.SCREEN_BRIGHTNESS,
            128,
        )
    }.getOrDefault(128)
    return (system / 255f).coerceIn(0.02f, 1f)
}

private fun applyBrightness(activity: Activity?, value: Float) {
    val act = activity ?: return
    val attrs = act.window.attributes
    attrs.screenBrightness = value.coerceIn(0.02f, 1f)
    act.window.attributes = attrs
}

/** 从 ContextWrapper 链上找 Activity（PlayerScreen 拿到的是 Context）。 */
private fun Context.findActivity(): Activity? {
    var ctx: Context = this
    while (ctx is ContextWrapper) {
        if (ctx is Activity) return ctx
        ctx = ctx.baseContext
    }
    return null
}

/**
 * 构造 ExoPlayer。
 *
 * <p>两个历史坑都在这里处理：header 已有 UA 时不再补默认 UA（否则 "UA1, UA2"
 * 会让 CDN 返回 400）；HLS 按「内容」而非路径后缀判定（`/proxy?do=m3u8&url=`
 * 的后缀在 query 里，DefaultMediaSourceFactory 推不出来）。</p>
 */
private fun buildPlayer(
    req: PlayRequest,
    subtitleUri: String? = null,
    softwareDecode: Boolean = false,
): ExoPlayer {
    val appContext = com.catclaw.video.CatClawApp.context()

    // 每次建播放器同步一次字幕延迟（设置里持久化的值）
    SubtitleDelay.load(appContext)

    val headers = LinkedHashMap(req.headers)
    val hasUa = headers.keys.any { it.equals("User-Agent", ignoreCase = true) }
    if (!hasUa) {
        headers["User-Agent"] = req.userAgent
            ?: "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 Chrome/124.0"
    }
    req.referer?.let { ref ->
        if (headers.keys.none { it.equals("Referer", ignoreCase = true) }) headers["Referer"] = ref
    }

    val httpFactory = DefaultHttpDataSource.Factory()
        .setDefaultRequestProperties(headers)
        .setAllowCrossProtocolRedirects(true)
        .setConnectTimeoutMs(15_000)
        .setReadTimeoutMs(20_000)

    // 本地视频（content:// / file://）走 DefaultDataSource，网络地址仍由 httpFactory 处理
    val dataSourceFactory = DefaultDataSource.Factory(appContext, httpFactory)

    val player = ExoPlayer.Builder(appContext)
        .setRenderersFactory(
            SubtitleDelay.RenderersFactory(appContext).apply {
                setEnableDecoderFallback(true)
                // TVBox 的「软解」开关：优先 c2.android / OMX.google 等软件解码器
                if (softwareDecode) {
                    setMediaCodecSelector(MediaCodecSelector.PREFER_SOFTWARE)
                }
            }
        )
        .setMediaSourceFactory(DefaultMediaSourceFactory(dataSourceFactory))
        .setAudioAttributes(
            AudioAttributes.Builder()
                .setUsage(C.USAGE_MEDIA)
                .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                .build(),
            true,
        )
        .build()

    val mediaItem = MediaItem.Builder().setUri(req.url).build()
    val baseSource: MediaSource = if (inferIsHls(req.url)) {
        HlsMediaSource.Factory(dataSourceFactory).createMediaSource(mediaItem)
    } else {
        ProgressiveMediaSource.Factory(dataSourceFactory).createMediaSource(mediaItem)
    }
    // 外挂字幕必须自己合并：DefaultMediaSourceFactory 才会处理 SubtitleConfiguration，
    // 这里直接 new 的 Hls/Progressive 源不会，字幕轨会静默丢失。
    val subtitle = subtitleConfiguration(appContext, subtitleUri)
    val mediaSource = if (subtitle != null) {
        MergingMediaSource(
            baseSource,
            SingleSampleMediaSource.Factory(dataSourceFactory)
                .createMediaSource(subtitle, C.TIME_UNSET),
        )
    } else {
        baseSource
    }
    player.setMediaSource(mediaSource)
    player.prepare()
    return player
}

/**
 * 创建播放器 View（TVBox PLAY_RENDER）：TextureView 兼容性好，SurfaceView 性能优先。
 * Media3 的 surface_type 只能在 inflate 时指定，所以用两份布局。
 */
internal fun createPlayerView(context: Context): PlayerView {
    val layout = if (Prefs.renderTexture(context)) {
        R.layout.view_player_texture
    } else {
        R.layout.view_player_surface
    }
    return LayoutInflater.from(context).inflate(layout, null, false) as PlayerView
}

/** 外挂字幕配置；URI 归一化 + 按真实文件名判定 MIME。 */
private fun subtitleConfiguration(
    context: Context,
    subtitleUri: String?,
): MediaItem.SubtitleConfiguration? {
    if (subtitleUri.isNullOrBlank()) return null
    return runCatching {
        val uri = normalizeSubtitleUri(Uri.parse(subtitleUri))
        val mime = subtitleMime(context, uri)
        MediaItem.SubtitleConfiguration.Builder(uri)
            .setMimeType(mime)
            .setLanguage("zh")
            .setSelectionFlags(C.SELECTION_FLAG_DEFAULT)
            .build()
    }.getOrNull()
}

/** SAF 部分选择器返回 `raw:/storage/...`，ExoPlayer 只认 file/content，需要归一化。 */
private fun normalizeSubtitleUri(uri: Uri): Uri {
    if (uri.scheme.equals("raw", ignoreCase = true)) {
        val path = uri.schemeSpecificPart ?: return uri
        return Uri.fromFile(File(path))
    }
    return uri
}

private fun subtitleMime(context: Context, uri: Uri): String {
    // content:// 的 lastPathSegment 常是文档 ID（如 msf:1000085150），没有扩展名，
    // 需要问 ContentResolver 要真实文件名，否则 VTT/ASS 会被当成 SRT 解析。
    val name = runCatching {
        context.contentResolver
            .query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
            ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0) else null }
    }.getOrNull()
        ?: uri.lastPathSegment
        ?: uri.toString()
    val lower = name.lowercase()
    return when {
        lower.endsWith(".ass") || lower.endsWith(".ssa") -> MimeTypes.TEXT_SSA
        lower.endsWith(".vtt") -> MimeTypes.TEXT_VTT
        lower.endsWith(".ttml") || lower.endsWith(".dfxp") -> MimeTypes.APPLICATION_TTML
        else -> MimeTypes.APPLICATION_SUBRIP
    }
}

private fun subtitleFileName(uri: String): String =
    runCatching { Uri.decode(Uri.parse(uri).lastPathSegment.orEmpty()) }
        .getOrNull()
        ?.takeIf { it.isNotBlank() }
        ?: "外挂字幕"

/** HLS 判定：URL 任意位置出现 m3u8（含 query 里的 do=m3u8）。 */
private fun inferIsHls(url: String): Boolean {
    val lower = url.lowercase()
    return lower.contains("m3u8") || lower.contains("application/vnd.apple.mpegurl")
}

private fun formatTime(ms: Long): String {
    val total = (ms / 1000).coerceAtLeast(0)
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%02d:%02d".format(m, s)
}
