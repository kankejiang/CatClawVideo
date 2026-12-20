@file:androidx.annotation.OptIn(androidx.media3.common.util.UnstableApi::class)

package com.catclaw.video.ui

import android.content.Context
import android.graphics.Color
import android.graphics.Outline
import android.view.LayoutInflater
import android.view.View
import android.view.ViewOutlineProvider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.hls.HlsMediaSource
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.catclaw.video.R

/** 直播播放器 / 列表静音预览共用的音频属性。 */
private fun liveAudioAttributes(): AudioAttributes = AudioAttributes.Builder()
    .setUsage(C.USAGE_MEDIA)
    .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
    .build()

/**
 * 列表预览能否交给播放页：必须是同一个直播源、预览没有失败、播放器实例也没有错误。
 * 纯逻辑抽出来便于单测；真正的 ExoPlayer 交接仍需要在真机验证。
 */
internal fun livePreviewHandoffEligible(
    previewUrl: String?,
    targetUrl: String?,
    failed: Boolean,
    playerError: Boolean,
): Boolean = !previewUrl.isNullOrBlank() && previewUrl == targetUrl && !failed && !playerError

/**
 * 直播列表舞台的「静音预览」控制器。
 *
 * <p>列表页当前选中的频道会在舞台里自动起一个 ExoPlayer：静音、不抢音频焦点；
 * 第一帧出来之前舞台继续显示原来的频道 ident，出来后才露出画面。点「观看直播」/ 舞台进播放页时，
 * 通过 [prepareHandoff] → [takeForPlayer] 把**同一个 ExoPlayer 实例**交给 LivePlayerScreen：
 * 只取消静音、恢复音频焦点并继续播放，不重建播放器、不重新 prepare。预览加载失败则退回 ident，
 * 进入播放页时由播放页新建播放器重试。</p>
 *
 * <p>由 AppContainer 持有；离开列表页（切 Tab 等）时 [onListDisposed] 释放，
 * 若已准备交接给播放页则保留到 [takeForPlayer] 取走。</p>
 */
internal class LivePreviewController {
    var player by mutableStateOf<ExoPlayer?>(null)
        private set
    var url by mutableStateOf<String?>(null)
        private set
    var ready by mutableStateOf(false)
        private set

    private var failed: Boolean = false
    private var handoffUrl: String? = null
    private var listener: Player.Listener? = null
    private var pausedByHost: Boolean = false

    /** 开始（或复用）某个源的静音预览；换频道时释放旧预览。 */
    fun start(context: Context, targetUrl: String) {
        if (url == targetUrl && player != null && !failed) return
        release()
        val p = buildLiveExoPlayer(context.applicationContext, targetUrl, handleAudioFocus = false, muted = true)
        val l = object : Player.Listener {
            override fun onRenderedFirstFrame() {
                if (player === p && !failed) ready = true
            }

            override fun onPlayerError(error: PlaybackException) {
                if (player === p) {
                    failed = true
                    ready = false
                }
            }
        }
        listener = l
        player = p
        url = targetUrl
        ready = false
        failed = false
        handoffUrl = null
        pausedByHost = false
        p.addListener(l)
    }

    /**
     * 用户要进播放页：标记把这个预览播放器交接过去。只有同一 URL 且预览未失败时成立；
     * 必须在导航前调用，避免列表页 onDispose 先把它释放。
     */
    fun prepareHandoff(targetUrl: String): Boolean {
        val p = player ?: return false
        if (!livePreviewHandoffEligible(url, targetUrl, failed, p.playerError != null)) return false
        handoffUrl = targetUrl
        return true
    }

    /**
     * 播放页首次组合时取走预览播放器：移除预览监听、取消静音、恢复音频焦点并继续播放。
     * 返回 null 表示没有可交接的预览（调用方应新建播放器）。
     */
    fun takeForPlayer(targetUrl: String): ExoPlayer? {
        // 上一次导航若没真正进入播放页，可能留下别的 URL 的交接标记：这里清掉，避免泄漏。
        if (handoffUrl != null && handoffUrl != targetUrl) {
            release()
            return null
        }
        if (handoffUrl != targetUrl) return null
        val p = player
        handoffUrl = null
        if (p == null || !livePreviewHandoffEligible(url, targetUrl, failed, p.playerError != null)) {
            release()
            return null
        }
        listener?.let { p.removeListener(it) }
        listener = null
        player = null
        url = null
        ready = false
        failed = false
        pausedByHost = false
        // 预览时关闭了音频焦点管理（静音不抢其他 App 的音频）；交给播放页时恢复，开始出声。
        p.setAudioAttributes(liveAudioAttributes(), true)
        p.volume = 1f
        p.playWhenReady = true
        return p
    }

    /** 列表页销毁：若没有待交接的预览就释放，否则留给 LivePlayerScreen 取走。 */
    fun onListDisposed() {
        if (handoffUrl != null && player != null && !failed) return
        release()
    }

    /** App 退到后台：暂停静音预览（不改变用户对播放页的暂停状态；预览控制器只在列表页使用）。 */
    fun onHostStop() {
        val p = player ?: return
        if (p.playWhenReady) {
            pausedByHost = true
            p.playWhenReady = false
        }
    }

    /** 回到前台：恢复被 [onHostStop] 暂停的预览。 */
    fun onHostStart() {
        val p = player ?: return
        if (pausedByHost) {
            pausedByHost = false
            p.playWhenReady = true
        }
    }

    fun release() {
        val p = player
        listener?.let { p?.removeListener(it) }
        listener = null
        player = null
        url = null
        ready = false
        failed = false
        handoffUrl = null
        pausedByHost = false
        p?.let { runCatching { it.release() } }
    }
}

/** 舞台预览快照：视频层与 ready 状态（未 ready 时舞台继续画 ident）。 */
internal data class LiveStagePreview(
    val player: ExoPlayer,
    val ready: Boolean,
)

/**
 * 建一个直播 ExoPlayer（预览与播放页共用同一套参数）：
 * 列表预览用 muted=true + handleAudioFocus=false；播放页 muted=false + handleAudioFocus=true。
 * 交接后的播放器沿用原实例，不重新 build / prepare。
 */
internal fun buildLiveExoPlayer(
    context: Context,
    url: String,
    handleAudioFocus: Boolean,
    muted: Boolean,
): ExoPlayer = ExoPlayer.Builder(context)
    .setAudioAttributes(liveAudioAttributes(), handleAudioFocus)
    .build()
    .apply {
        val dataSource = DefaultHttpDataSource.Factory()
            .setUserAgent("okhttp/4.12.0")
            .setAllowCrossProtocolRedirects(true)
        setMediaSource(
            HlsMediaSource.Factory(dataSource)
                .createMediaSource(MediaItem.fromUri(url)),
        )
        volume = if (muted) 0f else 1f
        prepare()
        playWhenReady = true
    }

/**
 * 列表舞台的视频层：强制 TextureView（SurfaceView 无法可靠地被圆角裁剪 / 叠层覆盖），
 * 不抢触摸与遥控器焦点；预览更换播放器时用 key 重建 View（不重建 ExoPlayer）。
 */
@Composable
internal fun LivePreviewVideo(preview: LiveStagePreview, modifier: Modifier = Modifier) {
    key(preview.player) {
        AndroidView(
            modifier = modifier,
            factory = { ctx ->
                (LayoutInflater.from(ctx).inflate(R.layout.view_player_texture, null, false) as PlayerView).apply {
                    useController = false
                    keepScreenOn = true
                    player = preview.player
                    resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                    isFocusable = false
                    isClickable = false
                    setBackgroundColor(Color.BLACK)
                    // AndroidView 的圆角裁剪在不同系统版本上表现不一致：让 PlayerView 自己按圆角轮廓裁剪。
                    clipToOutline = true
                    outlineProvider = object : ViewOutlineProvider() {
                        override fun getOutline(view: View, outline: Outline) {
                            if (view.width > 0 && view.height > 0) {
                                val radius = 22f * ctx.resources.displayMetrics.density
                                outline.setRoundRect(0, 0, view.width, view.height, radius)
                            }
                        }
                    }
                }
            },
            update = { view ->
                if (view.player !== preview.player) view.player = preview.player
            },
            onRelease = { view ->
                // 只解绑视图，不 release 播放器：它由预览控制器持有，可能已经交接给播放页。
                view.player = null
            },
        )
    }
}
