package com.catclaw.video.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.Subtitles
import androidx.compose.material.icons.filled.SubtitlesOff
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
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
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 播放页（移植自 MAUI 版 `VideoPlayerViewHandler` + Media3 集成，并补上自动换线）。
 *
 * <p>原版真机实测踩过的坑，这里逐条实现：</p>
 *
 * <ol>
 *   <li><b>双 UA 会导致 CDN 400</b>：header 里已有 `User-Agent` 时，绝不能再用
 *       `setUserAgent()` 设一次——会被拼成 `"UA1, UA2"`，夸克 CDN 直接回 400。</li>
 *   <li><b>HLS 必须显式指定 MIME</b>：爬虫给的地址常是 `/proxy?do=m3u8&url=…`，
 *       后缀藏在 query 里，按 URI 路径后缀推不出 HLS → `UnrecognizedInputFormatException`。</li>
 *   <li><b>地址可能是网页而不是流</b>：实测 `.../share/xxx` 返回 `text/html`，
 *       直接交给播放器就是 `ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED`。
 *       这类地址要先嗅探出真直链。</li>
 *   <li><b>坏线路要自动跳到下一条</b>：原版看门狗与换线逻辑的核心诉求，
 *       这里简化为「本条线路解析/播放失败 → 同影片下一条线路同名剧集」。</li>
 * </ol>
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

    var sourceIndex by remember { mutableIntStateOf(initialSourceIndex) }
    /** 当前剧集索引（「下一集」会推进它）。 */
    var episodeIndex by remember { mutableIntStateOf(initialEpisodeIndex) }
    var playRequest by remember { mutableStateOf<PlayRequest?>(null) }
    var resolving by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }
    var player by remember { mutableStateOf<ExoPlayer?>(null) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }
    var positionMs by remember { mutableLongStateOf(initialPositionMs) }
    var durationMs by remember { mutableLongStateOf(0L) }
    var triedSourceIndexes by remember { mutableStateOf(setOf(initialSourceIndex)) }
    var statusText by remember { mutableStateOf("") }
    var danmakuCues by remember { mutableStateOf<List<com.catclaw.video.data.danmaku.DanmakuSource.Cue>>(emptyList()) }
    var danmakuOn by remember { mutableStateOf(true) }

    val currentSource = sourceList.getOrNull(sourceIndex)
    val episode: VodEpisode? = currentSource?.episodes?.getOrNull(episodeIndex)
        ?: currentSource?.episodes?.firstOrNull()

    /** 从未尝试过的下一条线路（自动换线用）。 */
    fun nextUntried(from: Int): Int? =
        sourceList.indices.firstOrNull { idx -> idx != from && idx !in triedSourceIndexes }

    /** 解析地址（含网页嗅探），失败则换下一条线路重试。 */
    suspend fun resolveAndPrepare(autoSwitch: Boolean): Boolean {
        resolving = true
        error = null
        statusText = ""
        // 每次重新解析都从「当前线路」重新计数，否则手动重试会立刻误判「都试过了」
        triedSourceIndexes = setOf(sourceIndex)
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

                // ③ 网页型地址先嗅探真直链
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
                // ④ 自动换下一条线路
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

    // 首次解析
    LaunchedEffect(item.sourceKey, item.id, episodeIndex) {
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
        if (danmakuCues.isNotEmpty()) {
            statusText = "弹幕 ${danmakuCues.size} 条"
        }
    }

    // 建/重建 player
    LaunchedEffect(playRequest) {
        val req = playRequest ?: return@LaunchedEffect
        player?.release()
        val p = buildPlayer(req)
        player = p
        playerView?.player = p
        p.playWhenReady = true
        p.seekTo(initialPositionMs)

        p.addListener(object : Player.Listener {
            override fun onPlayerError(e: PlaybackException) {
                // 播放期失败同样尝试换线（起播阶段失败最有价值；已播很久多半是网络抖动）
                val playedLong = p.currentPosition > 15_000
                val next = nextUntried(sourceIndex)
                if (!playedLong && next != null) {
                    scope.launch {
                        statusText = "播放失败（${e.errorCodeName}），正在换线…"
                        sourceIndex = next
                        triedSourceIndexes = triedSourceIndexes + next
                        delay(500)
                        resolveAndPrepare(autoSwitch = true)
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

        while (true) {
            delay(5000)
            if (p.playbackState != Player.STATE_IDLE) {
                positionMs = p.currentPosition.coerceAtLeast(0)
                if (durationMs <= 0) durationMs = p.duration.coerceAtLeast(0)
            }
        }
    }

    DisposableEffect(Unit) {
        onDispose {
            val p = player ?: return@onDispose
            val pos = p.currentPosition.coerceAtLeast(0)
            val dur = p.duration.coerceAtLeast(0)
            if (pos > 3000) {
                container.db.upsertHistory(
                    item,
                    sourceList.getOrNull(sourceIndex)?.name,
                    episode?.name,
                    pos,
                    dur,
                )
            }
            p.release()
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
                    playerView = this
                    player?.let { this.player = it }
                }
            },
        )

        // 弹幕层：盖在视频上方、控制条下方
        DanmakuLayer(
            positionMs = positionMs,
            cues = danmakuCues,
            enabled = danmakuOn,
            modifier = Modifier.fillMaxSize(),
        )

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .statusBarsPadding()
                .background(Color.Black.copy(alpha = 0.45f))
                .padding(horizontal = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconButton(onClick = onBack) {
                Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "返回", tint = Color.White)
            }
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = "${item.title} · ${episode?.name.orEmpty()}",
                    style = MaterialTheme.typography.bodySmall,
                    color = Color.White,
                    maxLines = 1,
                )
                Text(
                    text = buildString {
                        append(currentSource?.name.orEmpty())
                        if (durationMs > 0) {
                            append(" · ").append(fmt(positionMs)).append(" / ").append(fmt(durationMs))
                        }
                        if (statusText.isNotEmpty()) append(" · ").append(statusText)
                    },
                    style = MaterialTheme.typography.labelSmall,
                    color = Color.White.copy(alpha = 0.7f),
                    maxLines = 2,
                )
            }
            // 弹幕开关（有弹幕时才显示）
            if (danmakuCues.isNotEmpty()) {
                IconButton(onClick = { danmakuOn = !danmakuOn }) {
                    Icon(
                        imageVector = if (danmakuOn) Icons.Default.Subtitles else Icons.Default.SubtitlesOff,
                        contentDescription = if (danmakuOn) "关闭弹幕" else "开启弹幕",
                        tint = if (danmakuOn) MaterialTheme.colorScheme.primary else Color.White.copy(alpha = 0.6f),
                    )
                }
            }
            // 手动换到下一条线路（跳过当前）
            if (sourceList.size > 1) {
                IconButton(onClick = {
                    val next = sourceList.indices.firstOrNull { it != sourceIndex }
                    if (next != null) {
                        sourceIndex = next
                        triedSourceIndexes = setOf(next)
                        scope.launch { resolveAndPrepare(autoSwitch = true) }
                    }
                }) {
                    Icon(Icons.Default.SwapHoriz, contentDescription = "换线", tint = Color.White)
                }
            }
            // 下一集
            val hasNext = (episodeIndex + 1) < (currentSource?.episodes?.size ?: 0)
            if (hasNext) {
                IconButton(onClick = {
                    episodeIndex += 1
                    playRequest = null
                    triedSourceIndexes = setOf(sourceIndex)
                    scope.launch { resolveAndPrepare(autoSwitch = true) }
                }) {
                    Icon(Icons.Default.SkipNext, contentDescription = "下一集", tint = Color.White)
                }
            }
        }

        if (resolving) {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    CircularProgressIndicator(color = Color.White)
                    if (statusText.isNotEmpty()) {
                        Spacer(Modifier.height(12.dp))
                        Text(statusText, color = Color.White.copy(alpha = 0.8f), style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
        }

        error?.let { msg ->
            Box(
                modifier = Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.85f)),
                contentAlignment = Alignment.Center,
            ) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.padding(24.dp),
                ) {
                    Text("无法播放", style = MaterialTheme.typography.titleMedium, color = Color.White)
                    Spacer(Modifier.height(8.dp))
                    Text(
                        msg,
                        style = MaterialTheme.typography.bodySmall,
                        color = Color.White.copy(alpha = 0.8f),
                    )
                    if (sourceList.size > 1) {
                        Spacer(Modifier.height(6.dp))
                        Text(
                            "已试过 ${triedSourceIndexes.size}/${sourceList.size} 条线路",
                            style = MaterialTheme.typography.labelSmall,
                            color = Color.White.copy(alpha = 0.6f),
                        )
                    }
                    Spacer(Modifier.height(16.dp))
                    Row {
                        OutlinedButton(onClick = {
                            scope.launch { resolveAndPrepare(autoSwitch = true) }
                        }) { Text("重试", color = Color.White) }
                        Spacer(Modifier.width(12.dp))
                        OutlinedButton(onClick = onBack) { Text("返回换线", color = Color.White) }
                    }
                }
            }
        }
    }
}

/**
 * 构造 ExoPlayer。
 *
 * <p>坑 ①（双 UA）与坑 ②（HLS MIME）在这里处理。</p>
 */
private fun buildPlayer(req: PlayRequest): ExoPlayer {
    val appContext = com.catclaw.video.CatClawApp.context()

    // ① 请求头原样透传；只在没有 UA 时补默认 UA（否则 "UA1, UA2" 致 CDN 400）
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
        .setConnectTimeoutMs(15000)
        .setReadTimeoutMs(20000)

    val player = ExoPlayer.Builder(appContext)
        .setMediaSourceFactory(DefaultMediaSourceFactory(httpFactory))
        .build()

    // ② 按「内容」而非「路径后缀」判 HLS：爬虫地址常是 /proxy?do=m3u8&url=…，
    //    DefaultMediaSourceFactory 推不出类型，必须显式给 HlsMediaSource。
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

private fun fmt(ms: Long): String {
    val total = ms / 1000
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%02d:%02d".format(m, s)
}
