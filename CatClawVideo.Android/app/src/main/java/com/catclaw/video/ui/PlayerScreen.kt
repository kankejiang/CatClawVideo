package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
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
import androidx.compose.material.icons.filled.Subtitles
import androidx.compose.material.icons.filled.SubtitlesOff
import androidx.compose.material.icons.filled.VideoLibrary
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.MediaSource
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.provider.PlayUrlSniffer
import com.catclaw.video.ui.components.EpisodePickerSheet
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 播放页。
 *
 * <p>业务逻辑（解析 / 嗅探 / 自动换线）沿用原实现，改动集中在：</p>
 * <ul>
 *   <li><b>续播</b>：`initialPositionMs` 只在首帧 seek 一次，之后换集不会跳回起点；</li>
 *   <li><b>选集</b>：右上角/右下角都能打开选集弹层（线路 + 剧集同屏）；</li>
 *   <li><b>叠层</b>：顶栏用渐变遮罩压住画面，不再是一整条黑底横条；</li>
 *   <li><b>弹幕</b>：位置按帧插值（原来是每 5s 跳一次），暂停时停止推进。</li>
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
    onBack: () -> Unit,
) {
    val scope = rememberCoroutineScope()

    var sourceIndex by remember { mutableIntStateOf(initialSourceIndex.coerceAtLeast(0)) }
    var episodeIndex by remember { mutableIntStateOf(initialEpisodeIndex.coerceAtLeast(0)) }
    /** 换线（手动或自动）时递增，用来重新触发解析；换集靠 episodeIndex 自身变化。 */
    var lineEpoch by remember { mutableIntStateOf(0) }

    var playRequest by remember { mutableStateOf<PlayRequest?>(null) }
    var resolving by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }
    var player by remember { mutableStateOf<ExoPlayer?>(null) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }
    var positionMs by remember { mutableLongStateOf(0L) }
    var durationMs by remember { mutableLongStateOf(0L) }
    var triedSourceIndexes by remember { mutableStateOf(setOf(initialSourceIndex)) }
    var statusText by remember { mutableStateOf("") }
    var danmakuCues by remember {
        mutableStateOf<List<com.catclaw.video.data.danmaku.DanmakuSource.Cue>>(emptyList())
    }
    var danmakuOn by remember { mutableStateOf(true) }
    var playing by remember { mutableStateOf(false) }
    var showEpisodePicker by remember { mutableStateOf(false) }
    /** 只消费一次的续播起点。 */
    var pendingSeekMs by remember { mutableLongStateOf(initialPositionMs) }

    val currentSource = sourceList.getOrNull(sourceIndex)
    val episode: VodEpisode? = currentSource?.episodes?.getOrNull(episodeIndex)
        ?: currentSource?.episodes?.firstOrNull()

    // onDispose 只会捕获首次组合时的局部变量；集名/线路名必须用 rememberUpdatedState
    // 才能在退出时写入正确的那一集（否则永远记成第一集）。
    val latestEpisodeName = androidx.compose.runtime.rememberUpdatedState(episode?.name)
    val latestSourceName = androidx.compose.runtime.rememberUpdatedState(currentSource?.name)

    fun saveProgress() {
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
            )
        }
    }

    fun nextUntried(from: Int): Int? =
        sourceList.indices.firstOrNull { idx -> idx != from && idx !in triedSourceIndexes }

    suspend fun resolveAndPrepare(autoSwitch: Boolean, resetTried: Boolean = true): Boolean {
        resolving = true
        error = null
        statusText = ""
        player?.pause()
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

                // 网页型地址先嗅探真直链（/share/xxx 返回 text/html 时直接给 ExoPlayer 必挂）
                if (req.url.isNotBlank() && PlayUrlSniffer.looksLikeWebPage(req.url)) {
                    statusText = "正在从播放页嗅探直链…"
                    val sniffed = PlayUrlSniffer.sniff(req.url)
                    if (sniffed != null) {
                        statusText = "已嗅探到直链"
                        req = req.copy(url = sniffed)
                    } else {
                        statusText = ""
                        throw IllegalStateException("该线路返回的是网页且未嗅探到视频直链")
                    }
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
        resolveAndPrepare(autoSwitch = true)
    }

    // 弹幕：按订阅模板拉一次（片名 + 集名填占位符）
    LaunchedEffect(item.id, episode?.name) {
        val tpl = container.danmakuTemplate
        if (tpl.isNullOrBlank()) return@LaunchedEffect
        danmakuCues = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            runCatching {
                com.catclaw.video.data.danmaku.DanmakuSource.load(
                    tpl, item.title, episode?.name.orEmpty(),
                )
            }.getOrDefault(emptyList())
        }
        if (danmakuCues.isNotEmpty()) statusText = "弹幕 ${danmakuCues.size} 条"
    }

    // 建/重建 player
    LaunchedEffect(playRequest) {
        val req = playRequest ?: return@LaunchedEffect
        player?.release()
        val p = buildPlayer(req)
        player = p
        playerView?.player = p
        p.playWhenReady = true
        if (pendingSeekMs > 0) {
            p.seekTo(pendingSeekMs)
            pendingSeekMs = 0L
        }

        p.addListener(object : Player.Listener {
            override fun onIsPlayingChanged(isPlaying: Boolean) {
                playing = isPlaying
            }

            override fun onPlayerError(e: PlaybackException) {
                // 起播阶段失败最有价值；已播超过 15s 多半是网络抖动，不再连环换线
                val playedLong = p.currentPosition > 15_000
                val next = nextUntried(sourceIndex)
                if (!playedLong && next != null) {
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
                if (state == Player.STATE_READY) {
                    durationMs = p.duration.coerceAtLeast(0)
                    error = null
                }
            }
        })

        // 进度轮询：500ms 足够驱动弹幕与进度文本，又不至于耗电
        while (true) {
            delay(500)
            if (p.playbackState != Player.STATE_IDLE) {
                positionMs = p.currentPosition.coerceAtLeast(0)
                if (durationMs <= 0) durationMs = p.duration.coerceAtLeast(0)
            }
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            saveProgress()
            player?.release()
            player = null
        }
    }

    Box(modifier = Modifier.fillMaxSize().background(Color.Black)) {
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { ctx ->
                PlayerView(ctx).apply {
                    useController = true
                    resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                    setShowBuffering(PlayerView.SHOW_BUFFERING_WHEN_PLAYING)
                    keepScreenOn = true
                    playerView = this
                    player?.let { this.player = it }
                }
            },
        )

        DanmakuLayer(
            positionMs = positionMs,
            cues = danmakuCues,
            enabled = danmakuOn,
            playing = playing,
            modifier = Modifier.fillMaxSize(),
        )

        // 顶部渐变叠层
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .background(
                    Brush.verticalGradient(
                        listOf(Color.Black.copy(alpha = 0.82f), Color.Transparent),
                    )
                )
                .statusBarsPadding()
                .padding(horizontal = Space.xs, vertical = Space.xs),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = onBack) {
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
                                append(formatTime(positionMs)).append(" / ").append(formatTime(durationMs))
                            }
                            if (statusText.isNotEmpty()) append(" · ").append(statusText)
                        },
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White.copy(alpha = 0.72f),
                        maxLines = 2,
                    )
                }
                if (danmakuCues.isNotEmpty()) {
                    IconButton(onClick = { danmakuOn = !danmakuOn }) {
                        Icon(
                            imageVector = if (danmakuOn) Icons.Default.Subtitles else Icons.Default.SubtitlesOff,
                            contentDescription = if (danmakuOn) "关闭弹幕" else "开启弹幕",
                            tint = if (danmakuOn) CatClaw.colors.brand else Color.White.copy(alpha = 0.6f),
                        )
                    }
                }
                IconButton(onClick = { showEpisodePicker = true }) {
                    Icon(Icons.Default.VideoLibrary, contentDescription = "选集", tint = Color.White)
                }
            }
        }

        // 右下角选集入口：单手握持时比顶栏更好点
        Box(
            modifier = Modifier
                .align(Alignment.BottomEnd)
                .navigationBarsPadding()
                .padding(end = Space.lg, bottom = 96.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(Color.Black.copy(alpha = 0.5f))
                .border(1.dp, Color.White.copy(alpha = 0.18f), RoundedCornerShape(Radius.pill))
                .clickable { showEpisodePicker = true }
                .padding(horizontal = Space.md, vertical = Space.sm),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Default.VideoLibrary,
                    contentDescription = null,
                    tint = Color.White,
                    modifier = Modifier.size(15.dp),
                )
                Spacer(Modifier.width(5.dp))
                Text(
                    text = "选集 ${episodeIndex + 1}/${currentSource?.episodes?.size ?: 0}",
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White,
                )
            }
        }

        if (resolving) {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    CircularProgressIndicator(color = Color.White)
                    if (statusText.isNotEmpty()) {
                        Spacer(Modifier.height(Space.md))
                        Text(
                            text = statusText,
                            color = Color.White.copy(alpha = 0.8f),
                            style = MaterialTheme.typography.bodySmall,
                        )
                    }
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
                        androidx.compose.material3.OutlinedButton(
                            onClick = onBack,
                            shape = RoundedCornerShape(Radius.md),
                        ) {
                            Text("返回", color = Color.White, style = MaterialTheme.typography.labelLarge)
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
                                Text("换线", color = Color.White, style = MaterialTheme.typography.labelLarge)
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
                    val lineChanged = newSource != sourceIndex
                    sourceIndex = newSource
                    episodeIndex = newEpisode
                    if (lineChanged) lineEpoch++
                }
            },
            onDismiss = { showEpisodePicker = false },
        )
    }
}

/**
 * 构造 ExoPlayer。
 *
 * <p>两个历史坑都在这里处理：header 已有 UA 时不再补默认 UA（否则 "UA1, UA2"
 * 会让 CDN 返回 400）；HLS 按「内容」而非路径后缀判定（`/proxy?do=m3u8&url=`
 * 的后缀在 query 里，DefaultMediaSourceFactory 推不出来）。</p>
 */
private fun buildPlayer(req: PlayRequest): ExoPlayer {
    val appContext = com.catclaw.video.CatClawApp.context()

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

    val player = ExoPlayer.Builder(appContext)
        .setMediaSourceFactory(DefaultMediaSourceFactory(httpFactory))
        .build()

    val mediaSource: MediaSource = if (inferIsHls(req.url)) {
        HlsMediaSource.Factory(httpFactory).createMediaSource(MediaItem.fromUri(req.url))
    } else {
        ProgressiveMediaSource.Factory(httpFactory).createMediaSource(MediaItem.fromUri(req.url))
    }
    player.setMediaSource(mediaSource)
    player.prepare()
    return player
}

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
