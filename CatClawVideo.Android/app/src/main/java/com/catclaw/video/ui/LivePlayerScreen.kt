package com.catclaw.video.ui

import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.view.KeyEvent
import androidx.activity.compose.BackHandler
import androidx.annotation.OptIn
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.common.VideoSize
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.ui.AspectRatioFrameLayout
import com.catclaw.video.TvKeyRouter
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.device.DeviceProfile
import com.catclaw.video.data.live.EpgApi
import com.catclaw.video.data.live.EpgItem
import com.catclaw.video.data.prefs.Prefs
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 新版直播播放页（独立于点播播放页 PlayerScreen，不复用其控制层）。
 *
 * <p>形态：</p>
 * <ul>
 *   <li>手机竖屏 —— 顶部 16:9 实时画面 + 下方「ON AIR 直播控制台」（正在播出 / 接下来、
 *       只读进度、同组频道横滑、今日节目单、线路 / 设置入口）。</li>
 *   <li>电视 / 手机全屏横屏 —— 全屏画面 + 自动收起的直播叠加（顶栏频道信息、左右换台、
 *       底栏节目与 4 个主操作、换台 HUD、数字键直达、缓冲 / 暂停 / 错误浮层）。</li>
 * </ul>
 *
 * <p>保留的旧能力：HlsMediaSource 直连、同名频道多线路合并、EPG 7 天 / 回看、
 * 缓冲超时先换线路再换台、数字键换台、CH+/CH−、切后台暂停、记忆上次频道与全局偏好。
 * 新增：暂停 / 收藏、回看态回到直播、只读进度（直播不支持拖动 / 快进）、
 * 手机全屏按钮（不再一进页面就强制横屏）、纯遥控可达的频道 / 节目单 / 设置统一面板。</p>
 */
@OptIn(UnstableApi::class)
@Composable
fun LivePlayerScreen(
    container: AppContainer,
    initialTitle: String,
    initialUrl: String,
    channels: List<LiveChannel>,
    initialIndex: Int,
    onBack: () -> Unit,
) {
    val context = LocalContext.current
    val hostActivity = remember(context) { context.findHostActivity() }
    val isTv = remember(context) { DeviceProfile.isTv(context) }
    val configuration = LocalConfiguration.current
    val isLandscapeMode = isTv || configuration.orientation == Configuration.ORIENTATION_LANDSCAPE

    /** 逻辑频道（同名多条地址 → 多线路）。 */
    val entries = remember(channels) { buildLiveEntries(channels) }
    fun flatToEntry(flat: Int): Int {
        val ch = channels.getOrNull(flat) ?: return 0
        return entries.indexOfFirst { it.group == ch.group && it.name == ch.name }.coerceAtLeast(0)
    }

    val initialEntryIndex = flatToEntry(initialIndex.coerceIn(0, (channels.size - 1).coerceAtLeast(0)))
    var index by remember(entries) { mutableIntStateOf(initialEntryIndex) }
    // 同名多线路的频道：列表里选中的是第几条线路，播放页就从那一条开始。
    // 这样「舞台静音预览的 URL」与播放页初始 URL 一致，才能直接交接同一个 ExoPlayer。
    val initialSourceIndex = remember(entries, initialEntryIndex) {
        liveInitialSourceIndex(entries, initialEntryIndex, initialUrl)
    }
    var sourceIndex by remember(entries) { mutableIntStateOf(initialSourceIndex) }
    val entry = entries.getOrNull(index)
    val title = entry?.name ?: initialTitle
    val source = entry?.sources?.getOrNull(sourceIndex)

    // ── 播放源 / 回看 ─────────────────────────────────────────────
    var replayUrl by remember { mutableStateOf<String?>(null) }
    var replayItem by remember { mutableStateOf<EpgItem?>(null) }
    var replayDayOffset by remember { mutableIntStateOf(0) }
    val url = replayUrl ?: source?.url ?: initialUrl
    /** 任何「换台 / 换线路 / 回看 / 回直播 / 重试」都 +1，保证 ExoPlayer 一定重建（即使 URL 恰好相同）。 */
    var restartSeq by remember { mutableIntStateOf(0) }

    // ── 直播状态 ─────────────────────────────────────────────────
    var paused by remember { mutableStateOf(false) }
    var playbackState by remember { mutableIntStateOf(Player.STATE_IDLE) }
    var playerError by remember { mutableStateOf<String?>(null) }
    var sourceTries by remember { mutableIntStateOf(0) }
    var liveSpeedBps by remember { mutableLongStateOf(0L) }
    var liveVideoSize by remember { mutableStateOf(IntSize.Zero) }

    // ── EPG / 节目单 ─────────────────────────────────────────────
    var epgItems by remember { mutableStateOf<List<EpgItem>>(emptyList()) }
    var epgLoading by remember { mutableStateOf(true) }
    var epgDayOffset by remember { mutableIntStateOf(0) }
    var epgReloadTick by remember { mutableIntStateOf(0) }

    // ── 面板 / 叠加 / 提示 ───────────────────────────────────────
    var panel by remember { mutableStateOf<LivePlayerPanel?>(null) }
    var controlsVisible by remember { mutableStateOf(true) }
    var interactionTick by remember { mutableIntStateOf(0) }
    var numberBuffer by remember { mutableStateOf("") }
    var toast by remember { mutableStateOf<String?>(null) }
    var toastSeq by remember { mutableIntStateOf(0) }
    var zapEntryIndex by remember { mutableStateOf<Int?>(null) }
    var zapSeq by remember { mutableIntStateOf(0) }
    var fullscreenRequested by remember { mutableStateOf(false) }
    var favorites by remember { mutableStateOf(Prefs.liveFavorites(context).toSet()) }

    // ── 全局偏好（与「设置 → 直播」共用） ─────────────────────────
    var showLiveTime by remember { mutableStateOf(Prefs.liveShowTime(context)) }
    var showLiveSpeed by remember { mutableStateOf(Prefs.liveShowSpeed(context)) }
    var showLiveResolution by remember { mutableStateOf(Prefs.liveShowResolution(context)) }
    var timeoutIndex by remember { mutableIntStateOf(Prefs.liveConnectTimeoutIndex(context)) }
    val timeoutState = rememberUpdatedState(timeoutIndex)
    val reverseKeys = remember { Prefs.liveChannelReverse(context) }
    val crossGroup = remember { Prefs.liveCrossGroup(context) }
    val liveScope = rememberCoroutineScope()

    var nowMs by remember { mutableLongStateOf(System.currentTimeMillis()) }

    // ── 小工具 ───────────────────────────────────────────────────
    fun touch() {
        if (controlsVisible) interactionTick++ else controlsVisible = true
    }

    fun showToast(message: String) {
        toast = message
        toastSeq++
        touch()
    }

    fun showZap(targetIndex: Int) {
        zapEntryIndex = targetIndex
        zapSeq++
        touch()
    }

    fun openPanel(target: LivePlayerPanel) {
        panel = target
        numberBuffer = ""
        if (target == LivePlayerPanel.EPG && epgDayOffset != 0) epgDayOffset = 0
        touch()
    }

    fun closePanel() {
        panel = null
        if (epgDayOffset != 0) epgDayOffset = 0
        touch()
    }

    // ── 切台 / 切线路 ─────────────────────────────────────────────
    fun switchEntry(newIndex: Int) {
        if (entries.isEmpty()) return
        val target = ((newIndex % entries.size) + entries.size) % entries.size
        index = target
        sourceIndex = 0
        replayUrl = null
        replayItem = null
        replayDayOffset = 0
        sourceTries = 0
        paused = false
        playerError = null
        playbackState = Player.STATE_IDLE
        epgItems = emptyList()
        epgLoading = true
        epgDayOffset = 0
        epgReloadTick++
        numberBuffer = ""
        restartSeq++
        Prefs.setLiveLastChannel(context, entries[target].name)
        showZap(target)
        touch()
    }

    /**
     * 上下键换台（沿用旧版 TVBox getNextChannel 语义）：
     * 先在同分组内前后移动；到分组首尾时，开启跨分组则跳到相邻分组，否则本组循环。
     */
    fun switchChannelBy(delta: Int) {
        touch()
        if (entries.size <= 1) return
        val current = entries.getOrNull(index) ?: return
        val groupIndices = entries.indices.filter { entries[it].group == current.group }
        if (groupIndices.isEmpty()) {
            switchEntry(index + delta)
            return
        }
        val posInGroup = groupIndices.indexOf(index).coerceAtLeast(0)
        val nextPos = posInGroup + delta
        if (nextPos in groupIndices.indices) {
            switchEntry(groupIndices[nextPos])
            return
        }
        if (crossGroup) {
            val groups = entries.map { it.group }.distinct()
            if (groups.size > 1) {
                val groupIndex = groups.indexOf(current.group)
                val step = if (delta > 0) 1 else -1
                val targetGroup = groups[((groupIndex + step) % groups.size + groups.size) % groups.size]
                val targetIndices = entries.indices.filter { entries[it].group == targetGroup }
                if (targetIndices.isNotEmpty()) {
                    switchEntry(if (delta > 0) targetIndices.first() else targetIndices.last())
                    return
                }
            }
        }
        switchEntry(if (delta > 0) groupIndices.first() else groupIndices.last())
    }

    /**
     * 选中某条线路：清空回看 / 暂停 / 错误态，重建播放器，面板保持打开（设置里切线路时体验连续）。
     *
     * @param resetTries 用户手动切线 = true；缓冲超时自动切线 = false（保留已尝试次数，线路用完才能换台）。
     */
    fun applySource(target: Int, resetTries: Boolean) {
        val e = entry ?: return
        if (target !in e.sources.indices) return
        if (target == sourceIndex) {
            if (e.sources.size <= 1) showToast("当前频道只有 1 条线路") else touch()
            return
        }
        sourceIndex = target
        replayUrl = null
        replayItem = null
        replayDayOffset = 0
        numberBuffer = ""
        if (resetTries) sourceTries = 0
        paused = false
        playerError = null
        playbackState = Player.STATE_IDLE
        restartSeq++
        showToast(livePlayerSourceLabel(target, e.sources.size))
    }

    fun pickSource(target: Int) = applySource(target, resetTries = true)

    fun switchSource(delta: Int) {
        val e = entry ?: return
        if (e.sources.size <= 1) {
            showToast("当前频道只有 1 条线路")
            return
        }
        val target = ((sourceIndex + delta) % e.sources.size + e.sources.size) % e.sources.size
        pickSource(target)
    }

    // ── 播放器（HLS 直连 / 沿用旧版参数） ───────────────────────────
    // 从直播列表舞台点进来时，接管列表已经静音预览的同一个 ExoPlayer：
    // 只取消静音 + 继续播放，不重建实例、不重新 prepare。
    val previewPlayer = remember { container.livePreview.takeForPlayer(url) }
    val player = remember(url, restartSeq) {
        if (restartSeq == 0 && previewPlayer != null) {
            previewPlayer
        } else {
            buildLiveExoPlayer(context, url, handleAudioFocus = true, muted = false)
        }
    }

    fun togglePause() {
        // 缓冲 / 错误中没有「暂停」语义：画面尚未出 / 已中断；缓冲由超时换源接管。
        if (playerError != null || playbackState == Player.STATE_BUFFERING) return
        paused = !paused
        player.playWhenReady = !paused
        touch()
    }

    /** 错误态「重试」：重建播放器（重新 prepare），不是简单 resume 错误实例。 */
    fun retry() {
        playerError = null
        playbackState = Player.STATE_IDLE
        sourceTries = 0
        paused = false
        restartSeq++
        touch()
    }

    /**
     * 从节目单点「回看」：把节目起止时间代进 catchup-source，临时切到回看地址；
     * 切台 / 换线路 / 回直播都会清空回看态（沿用旧版行为并补齐元数据）。
     */
    fun startReplay(item: EpgItem) {
        val currentSource = source
        val replayAddr = currentSource?.let { buildReplayUrl(it, item) }
        if (replayAddr.isNullOrBlank()) {
            showToast("当前线路不支持回看，可切换线路后再试")
            return
        }
        val fromDay = epgDayOffset
        replayDayOffset = fromDay
        replayItem = item
        replayUrl = replayAddr
        sourceTries = 0
        paused = false
        playerError = null
        playbackState = Player.STATE_IDLE
        restartSeq++
        panel = null
        numberBuffer = ""
        // 回看之后「正在直播」行需要今天的 EPG；若之前在看往期日期，把日期拨回今天并重载。
        if (fromDay != 0) epgDayOffset = 0
        showToast("正在回看：${item.title}")
    }

    /** 回看态 → 回到当前频道的直播信号。 */
    fun goLive() {
        if (replayUrl == null && replayItem == null) {
            closePanel()
            return
        }
        replayUrl = null
        replayItem = null
        replayDayOffset = 0
        sourceTries = 0
        paused = false
        playerError = null
        playbackState = Player.STATE_IDLE
        numberBuffer = ""
        restartSeq++
        panel = null
        if (epgDayOffset != 0) epgDayOffset = 0
        showToast("已回到直播")
    }

    fun toggleFavorite(targetIndex: Int) {
        val target = entries.getOrNull(targetIndex) ?: return
        val nowFavorite = Prefs.toggleLiveFavorite(context, target.favoriteKey)
        favorites = Prefs.liveFavorites(context).toSet()
        showToast(if (nowFavorite) "已收藏 ${target.name}" else "已取消收藏 ${target.name}")
    }

    fun handleEpgPick(item: EpgItem) {
        when {
            item.isLive(nowMs) -> {
                // 正在播出的行：回看态下等于「回到直播」，否则收起面板继续看直播。
                if (replayUrl != null) goLive() else closePanel()
            }
            item.endMs <= nowMs -> {
                if (!source?.catchupSource.isNullOrBlank()) startReplay(item)
                else showToast("该频道当前线路不支持回看")
            }
            else -> showToast("该节目尚未开始 · 可在开始后从节目单观看")
        }
    }

    fun enterFullscreen() {
        if (isTv) return
        fullscreenRequested = true
        touch()
        hostActivity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
    }

    fun exitFullscreen() {
        fullscreenRequested = false
        hostActivity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
        touch()
    }

    /** 顶栏返回 / 系统返回统一：先关面板 → 手机全屏先退全屏 → 最后才离开播放页。 */
    fun handleBack() {
        when {
            panel != null -> closePanel()
            !isTv && isLandscapeMode && fullscreenRequested -> exitFullscreen()
            else -> onBack()
        }
    }

    // ── EPG 加载（7 天；标题 / 日期 / 手动重载变化时重取） ────────────
    val epgTemplate = Prefs.epgUrl(context).ifBlank {
        container.epgTemplate ?: EpgApi.DEFAULT_TEMPLATE
    }
    LaunchedEffect(title, epgTemplate, epgDayOffset, epgReloadTick) {
        epgLoading = true
        epgItems = emptyList()
        epgItems = EpgApi.load(epgTemplate, epgQueryName(title), epgDayMs(epgDayOffset))
        epgLoading = false
    }

    // ── 时钟 / 节目进度：每秒刷新一次（只读，无拖动） ─────────────────
    LaunchedEffect(Unit) {
        while (true) {
            nowMs = System.currentTimeMillis()
            delay(1000)
        }
    }
    LaunchedEffect(toastSeq) {
        if (toast == null) return@LaunchedEffect
        delay(2300)
        toast = null
    }
    LaunchedEffect(zapSeq) {
        if (zapEntryIndex == null) return@LaunchedEffect
        delay(1700)
        zapEntryIndex = null
    }

    // ── 新播放器初始化 / 释放 / 监听 / 超时换源（沿用旧版策略） ────────
    DisposableEffect(player) {
        playbackState = player.playbackState
        liveSpeedBps = 0L
        liveVideoSize = if (player.videoSize.width > 0 && player.videoSize.height > 0) {
            IntSize(player.videoSize.width, player.videoSize.height)
        } else {
            IntSize.Zero
        }
        var timeoutJob: Job? = null

        /** 准备/缓冲计时：超时后先换同频道线路，线路用完再换台（TVBox 超时换源）。 */
        fun armConnectTimeout() {
            timeoutJob?.cancel()
            timeoutJob = liveScope.launch {
                delay(livePlayerTimeoutSeconds(timeoutState.value) * 1000L)
                val current = entries.getOrNull(index) ?: return@launch
                if (current.sources.size > 1 && sourceTries < current.sources.size - 1) {
                    sourceTries++
                    val next = (sourceIndex + 1) % current.sources.size
                    applySource(next, resetTries = false)
                    showToast("超时，切换线路 ${next + 1}/${current.sources.size}")
                } else {
                    sourceTries = 0
                    if (entries.size > 1) {
                        showToast("超时，切换频道")
                        switchChannelBy(if (reverseKeys) -1 else 1)
                    } else {
                        // 只有一条流可换：重建播放器重新准备，避免一直卡在缓冲
                        playerError = null
                        paused = false
                        playbackState = Player.STATE_IDLE
                        restartSeq++
                    }
                }
            }
        }

        val listener = object : Player.Listener {
            override fun onPlayerError(error: PlaybackException) {
                timeoutJob?.cancel()
                playerError = error.errorCodeName
                // 错误浮层优先：若用户在频道 / 节目单 / 设置面板里，收掉面板露出「重试 / 切换线路」。
                panel = null
                numberBuffer = ""
                if (epgDayOffset != 0) epgDayOffset = 0
                controlsVisible = true
            }

            override fun onPlaybackStateChanged(state: Int) {
                playbackState = state
                when (state) {
                    Player.STATE_BUFFERING -> armConnectTimeout()
                    Player.STATE_READY -> {
                        timeoutJob?.cancel()
                        timeoutJob = null
                        sourceTries = 0
                    }
                    else -> timeoutJob?.cancel()
                }
            }

            override fun onVideoSizeChanged(videoSize: VideoSize) {
                liveVideoSize = IntSize(videoSize.width, videoSize.height)
            }
        }
        val analytics = object : AnalyticsListener {
            override fun onBandwidthEstimate(
                eventTime: AnalyticsListener.EventTime,
                sourceId: Int,
                bitrateEstimate: Long,
                totalBytesLoaded: Long,
            ) {
                liveSpeedBps = if (bitrateEstimate > 0) bitrateEstimate / 8 else 0L
            }
        }
        player.addListener(listener)
        player.addAnalyticsListener(analytics)
        // prepare() 在 remember 中已调用：监听器挂载时可能已经错过 BUFFERING 事件，
        // 补一次当前状态判断，否则首条流卡住时超时换源永远不会启动。
        when (player.playbackState) {
            Player.STATE_BUFFERING -> armConnectTimeout()
            Player.STATE_READY -> sourceTries = 0
            else -> Unit
        }
        // 从列表预览交接过来的播放器可能恰好已经报错：监听器挂不上旧错误，这里补一次。
        player.playerError?.let { error ->
            timeoutJob?.cancel()
            playerError = error.errorCodeName
            panel = null
            numberBuffer = ""
            controlsVisible = true
        }
        onDispose {
            timeoutJob?.cancel()
            player.removeAnalyticsListener(analytics)
            player.removeListener(listener)
            player.release()
        }
    }

    // 新播放器开始：清错误 / 暂停等上一路残留。画面尺寸交给上面的 DisposableEffect 从当前
    // player 读取，这样从列表预览交接过来的播放器不会把已经拿到的分辨率清掉。
    LaunchedEffect(url, restartSeq) {
        playerError = null
        paused = false
    }

    // 锁屏 / 切后台暂停直播，避免后台继续出声；回到前台显示「已暂停」，由用户决定继续。
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) {
        player.pause()
        paused = true
    }

    // ── 屏幕方向：TV 恒横屏；手机初始保持竖屏，只有点全屏 / 退全屏才改方向 ──
    DisposableEffect(Unit) {
        if (isTv) hostActivity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        (hostActivity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(true)
        onDispose {
            hostActivity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
            (hostActivity as? com.catclaw.video.MainActivity)?.setImmersivePlayer(false)
        }
    }

    // 系统返回：面板 → 关面板；手机全屏 → 退全屏；其余交给 NavHost 退出播放页。
    BackHandler(enabled = panel != null || (!isTv && isLandscapeMode && fullscreenRequested)) {
        handleBack()
    }

    // ── 自动收起（竖屏 / 横屏统一 4s；暂停 / 缓冲 / 错误 / 面板打开 / 数字输入时不收） ──
    val buffering = playbackState == Player.STATE_BUFFERING
    LaunchedEffect(isLandscapeMode) {
        controlsVisible = true
        interactionTick++
    }
    LaunchedEffect(buffering) { if (buffering) controlsVisible = true }
    LaunchedEffect(playerError) { if (playerError != null) controlsVisible = true }
    LaunchedEffect(
        controlsVisible,
        panel,
        paused,
        buffering,
        playerError,
        numberBuffer,
        interactionTick,
    ) {
        // 任意交互后重新计时 4 秒；竖屏的视频控制层同样自动收起（下方直播控制台保留）。
        // 暂停 / 缓冲 / 错误 / 面板 / 数字键输入期间不自动收起。
        if (!controlsVisible || panel != null || paused ||
            playerError != null || buffering || numberBuffer.isNotEmpty()
        ) {
            return@LaunchedEffect
        }
        delay(4000)
        controlsVisible = false
    }

    // 单击画面：唤出 / 收起视频控制层（横竖屏一致；暂停 / 缓冲 / 错误 / 数字输入时只保持显示）。
    // 双击画面：暂停 / 继续；暂停浮层背景不再吃单击，统一走这里。
    fun onVideoTap() {
        if (paused || playerError != null || buffering || numberBuffer.isNotEmpty()) {
            touch()
        } else if (controlsVisible) {
            controlsVisible = false
        } else {
            controlsVisible = true
            interactionTick++
        }
    }

    fun onVideoDoubleTap() {
        // 错误 / 缓冲 / 数字换台输入中不响应双击暂停（缓冲由超时换源接管，错误由浮层重试）。
        if (playerError != null || buffering || numberBuffer.isNotEmpty()) return
        togglePause()
    }

    // ── 遥控器 / 键盘键位（面板打开或错误态时让出按键给 Compose 焦点） ──
    val liveKeyHandler = rememberUpdatedState<(Int) -> Boolean> { keyCode ->
        if (!isLandscapeMode || entries.isEmpty()) {
            return@rememberUpdatedState false
        }
        if (panel != null) {
            // 面板内方向键 / 确定键 / 返回都交给 Compose 焦点系统；只有 INFO/MENU 这类
            // 不会作为文字输入的键可直接切 tab（频道搜索框正在输入时也不受影响）。
            return@rememberUpdatedState when (keyCode) {
                KeyEvent.KEYCODE_INFO, KeyEvent.KEYCODE_GUIDE -> { openPanel(LivePlayerPanel.EPG); true }
                KeyEvent.KEYCODE_MENU -> { openPanel(LivePlayerPanel.SETTINGS); true }
                else -> false
            }
        }
        if (playerError != null) return@rememberUpdatedState false
        val handled = when (keyCode) {
            in KeyEvent.KEYCODE_0..KeyEvent.KEYCODE_9 -> {
                val digit = (keyCode - KeyEvent.KEYCODE_0).toString()
                numberBuffer = (numberBuffer + digit).takeLast(3)
                touch()
                true
            }
            KeyEvent.KEYCODE_DPAD_UP -> { switchChannelBy(if (reverseKeys) -1 else 1); true }
            KeyEvent.KEYCODE_DPAD_DOWN -> { switchChannelBy(if (reverseKeys) 1 else -1); true }
            KeyEvent.KEYCODE_DPAD_LEFT -> { switchSource(-1); true }
            KeyEvent.KEYCODE_DPAD_RIGHT -> { switchSource(1); true }
            KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> {
                if (paused) togglePause() else openPanel(LivePlayerPanel.CHANNELS)
                true
            }
            // 遥控器 INFO / GUIDE；键盘 E 与原型一致
            KeyEvent.KEYCODE_INFO, KeyEvent.KEYCODE_GUIDE, KeyEvent.KEYCODE_E -> { openPanel(LivePlayerPanel.EPG); true }
            // MENU；键盘 M / S 与原型一致
            KeyEvent.KEYCODE_MENU, KeyEvent.KEYCODE_M, KeyEvent.KEYCODE_S -> { openPanel(LivePlayerPanel.SETTINGS); true }
            KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_MEDIA_PLAY, KeyEvent.KEYCODE_MEDIA_PAUSE -> { togglePause(); true }
            KeyEvent.KEYCODE_SPACE -> { togglePause(); true }
            KeyEvent.KEYCODE_F -> { toggleFavorite(index); true }
            else -> false
        }
        if (handled) {
            true
        } else {
            // 未消费的键（如音量、CH+/−）也唤醒控制栏；CH+/− 随后由 MainActivity 的 onChannelSwitch 处理
            touch()
            false
        }
    }
    val channelSwitchHandler = rememberUpdatedState<(Int) -> Boolean> { delta ->
        if (!isLandscapeMode || entries.isEmpty() || panel != null || playerError != null) {
            false
        } else {
            switchChannelBy(delta)
            true
        }
    }
    DisposableEffect(Unit) {
        TvKeyRouter.onLiveKey = { keyCode -> liveKeyHandler.value(keyCode) }
        TvKeyRouter.onChannelSwitch = { delta -> channelSwitchHandler.value(delta) }
        onDispose {
            TvKeyRouter.onLiveKey = null
            TvKeyRouter.onChannelSwitch = null
        }
    }

    // 数字键直达：2.5 秒（沿用旧版）后生效；支持 1..逻辑频道数；超范围提示「无此频道」。
    LaunchedEffect(numberBuffer) {
        if (numberBuffer.isEmpty()) return@LaunchedEffect
        delay(2500)
        val n = numberBuffer.toIntOrNull()
        numberBuffer = ""
        if (n != null && n in 1..entries.size) {
            switchEntry(n - 1)
        } else {
            showToast("无此频道")
        }
    }

    // ── 装配 UI 状态 + 回调 ──────────────────────────────────────
    val program = livePlayerProgramUi(
        epgItems = epgItems,
        epgLoading = epgLoading,
        replayItem = replayItem,
        replayDayOffset = replayDayOffset,
        nowMs = nowMs,
    )
    val upcoming = livePlayerUpcoming(epgItems, nowMs, 3)
    val resolutionText = if (showLiveResolution) livePlayerResolution(liveVideoSize.width, liveVideoSize.height) else null
    val speedText = if (showLiveSpeed && liveSpeedBps > 0L) formatLiveSpeed(liveSpeedBps) else null
    val canReplay = !source?.catchupSource.isNullOrBlank()

    val uiState = LivePlayerUiState(
        entries = entries,
        index = index,
        sourceIndex = sourceIndex,
        favorites = favorites,
        nowMs = nowMs,
        program = program,
        upcoming = upcoming,
        epgItems = epgItems,
        epgLoading = epgLoading,
        epgDayOffset = epgDayOffset,
        canReplay = canReplay,
        paused = paused,
        buffering = buffering,
        error = playerError,
        panel = panel,
        controlsVisible = controlsVisible,
        numberBuffer = numberBuffer,
        zapEntryIndex = zapEntryIndex,
        clock = formatLiveClock(nowMs),
        dateLabel = formatLiveDateTitle(0, nowMs),
        showTime = showLiveTime,
        showSpeed = showLiveSpeed,
        showResolution = showLiveResolution,
        resolutionText = resolutionText,
        speedText = speedText,
        timeoutIndex = timeoutIndex,
        toast = toast,
        isLandscape = isLandscapeMode,
    )

    val actions = LivePlayerActions(
        onBack = { handleBack() },
        onEnterFullscreen = { enterFullscreen() },
        onTogglePause = { togglePause() },
        onRetry = { retry() },
        onPickLine = { target -> pickSource(target) },
        onPickChannel = { target ->
            panel = null
            if (epgDayOffset != 0) epgDayOffset = 0
            switchEntry(target)
        },
        onPrevChannel = { switchChannelBy(-1) },
        onNextChannel = { switchChannelBy(1) },
        onToggleFavorite = { targetIndex -> toggleFavorite(targetIndex) },
        onOpenPanel = { target -> openPanel(target) },
        onClosePanel = { closePanel() },
        onEpgDayChange = { offset ->
            if (offset != epgDayOffset) {
                epgDayOffset = offset
                touch()
            }
        },
        onEpgPick = { item -> handleEpgPick(item) },
        onEpgReplay = { item -> startReplay(item) },
        onReloadEpg = {
            epgReloadTick++
            showToast("正在重新加载节目单")
        },
        onGoLive = { goLive() },
        onToggleShowTime = {
            showLiveTime = !showLiveTime
            Prefs.setLiveShowTime(context, showLiveTime)
            showToast(if (showLiveTime) "已开启时钟" else "已关闭时钟")
        },
        onToggleShowSpeed = {
            showLiveSpeed = !showLiveSpeed
            Prefs.setLiveShowSpeed(context, showLiveSpeed)
            showToast(if (showLiveSpeed) "已开启网速" else "已关闭网速")
        },
        onToggleShowResolution = {
            showLiveResolution = !showLiveResolution
            Prefs.setLiveShowResolution(context, showLiveResolution)
            showToast(if (showLiveResolution) "已开启分辨率" else "已关闭分辨率")
        },
        onCycleTimeout = {
            timeoutIndex = nextLivePlayerTimeoutIndex(timeoutIndex)
            Prefs.setLiveConnectTimeoutIndex(context, timeoutIndex)
            showToast("缓冲超时自动换源：${livePlayerTimeoutSeconds(timeoutIndex)} 秒")
        },
        onVideoTap = { onVideoTap() },
        onVideoDoubleTap = { onVideoDoubleTap() },
    )

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        val video: @Composable (Modifier) -> Unit = { modifier -> LivePlayerVideo(player, modifier) }
        if (isLandscapeMode) {
            LivePlayerLandscape(uiState, actions, video)
        } else {
            LivePlayerPortrait(uiState, actions, video)
        }
    }
}

/** 真实 ExoPlayer 画面：原生控制条关闭，控制层完全由 Compose 自绘；不抢遥控器焦点。 */
@OptIn(UnstableApi::class)
@Composable
private fun LivePlayerVideo(player: ExoPlayer, modifier: Modifier = Modifier) {
    AndroidView(
        modifier = modifier,
        factory = { ctx ->
            createPlayerView(ctx).apply {
                useController = false
                this.player = player
                resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                // 不让原生 View 抢走遥控器焦点，方向键统一交给 Compose / TvKeyRouter
                isFocusable = false
                keepScreenOn = true
            }
        },
        update = { view ->
            view.useController = false
            if (view.player !== player) view.player = player
        },
    )
}
