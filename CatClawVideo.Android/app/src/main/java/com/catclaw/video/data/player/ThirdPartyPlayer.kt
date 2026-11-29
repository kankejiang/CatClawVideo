package com.catclaw.video.data.player

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Parcelable
import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.prefs.Prefs
import org.json.JSONObject
import java.net.URLEncoder

/**
 * 第三方播放器调用（移植自 TVBox `player/thirdparty` 与 `PlayerHelper`）。
 *
 * <p>TVBox 的播放器编号：1=IJK、2=EXO、10=MX Player、11=Reex、12=Kodi、14=VLC。
 * 本项目内置播放器只有 ExoPlayer，固定编号 [INTERNAL]；1/0/-1 等都归一为内置，
 * 外部编号沿用 TVBox 的写法，订阅里的 `playerType` 可直接生效。</p>
 *
 * <p>各播放器的 Intent 契约按 TVBox 原实现逐条保留：</p>
 * <ul>
 *   <li>MX / Kodi 把请求头拼进 URL：`url|k=v&k=v`（值 URL 编码）；</li>
 *   <li>Reex 用 `reex.extra.http_header` 传 JSON 请求头；</li>
 *   <li>VLC 用 `subtitle_location` + `position`（秒），不支持请求头；</li>
 *   <li>MX 外挂字幕用 Parcelable[] 放进 `subs` / `subs.enable`。</li>
 * </ul>
 */
object ThirdPartyPlayer {

    /** 内置 ExoPlayer 的编号（与 TVBox 的 EXO 一致）。 */
    const val INTERNAL = 2

    /** 附近TVBox 局域网推送（TVBox 的 RemoteTVBox）。 */
    const val REMOTE = 13

    /** 播放器选项（UI 用）；[installed] 只对内置播放器恒为 true。 */
    data class Entry(
        val type: Int,
        val name: String,
        val installed: Boolean,
    )

    private data class Target(
        val type: Int,
        val name: String,
        /** 包名 → 播放 Activity（MX 有专业版/广告版两个包）。 */
        val packages: List<Pair<String, String>>,
    )

    private val TARGETS = listOf(
        Target(
            10, "MX Player",
            listOf(
                "com.mxtech.videoplayer.pro" to "com.mxtech.videoplayer.ActivityScreen",
                "com.mxtech.videoplayer.ad" to "com.mxtech.videoplayer.ad.ActivityScreen",
            ),
        ),
        Target(11, "Reex 播放器", listOf("xyz.re.player.ex" to "xyz.re.player.ex.MainActivity")),
        Target(12, "Kodi", listOf("org.xbmc.kodi" to "org.xbmc.kodi.Splash")),
        Target(14, "VLC", listOf("org.videolan.vlc" to "org.videolan.vlc.gui.video.VideoPlayerActivity")),
    )

    /** 编号归一：1/2/0/-1 都视为内置 ExoPlayer；13 是局域网推送。 */
    fun normalize(type: Int): Int =
        if (type == REMOTE || TARGETS.any { it.type == type }) type else INTERNAL

    fun name(type: Int): String {
        val t = normalize(type)
        return when (t) {
            INTERNAL -> "内置播放器"
            REMOTE -> "远程TVBox"
            else -> TARGETS.first { it.type == t }.name
        }
    }

    fun isInstalled(context: Context, type: Int): Boolean {
        val t = normalize(type)
        return when (t) {
            INTERNAL -> true
            REMOTE -> Prefs.remoteTvBox(context).isNotBlank()
            else -> resolve(context, t) != null
        }
    }

    fun options(context: Context): List<Entry> =
        listOf(
            Entry(INTERNAL, "内置播放器", true),
            Entry(REMOTE, "远程TVBox", Prefs.remoteTvBox(context).isNotBlank()),
        ) + TARGETS.map { Entry(it.type, it.name, resolve(context, it.type) != null) }

    /**
     * 拉起外部播放器播放 [req]。
     *
     * @param title 播放页标题（影片名 + 集名）
     * @param subtitle 外挂字幕 URI（可空）
     * @param progressMs 续播位置（毫秒）
     * @return 是否成功拉起；未安装 / 被系统拒绝时返回 false
     */
    fun launch(
        context: Context,
        type: Int,
        req: PlayRequest,
        title: String,
        subtitle: Uri?,
        progressMs: Long,
    ): Boolean {
        val t = normalize(type)
        if (t == INTERNAL) return false
        val headers = buildHeaders(req)
        if (t == REMOTE) {
            val host = Prefs.remoteTvBox(context)
            return RemoteTvBox.push(host, req.url, title, headers)
        }
        val pkg = resolve(context, t) ?: return false
        val urlWithHeaders = withHeaders(req.url, headers)
        return try {
            val intent = when (t) {
                10 -> mxIntent(pkg, urlWithHeaders, title, subtitle)
                11 -> reexIntent(pkg, req, headers, title, subtitle)
                12 -> kodiIntent(pkg, urlWithHeaders, title, subtitle)
                14 -> vlcIntent(pkg, req.url, title, subtitle, progressMs)
                else -> return false
            }
            // 非 Activity 的 Context 必须带 NEW_TASK
            if (context.findActivity() == null) {
                intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            context.startActivity(intent)
            true
        } catch (_: Throwable) {
            false
        }
    }

    // ── 各播放器 Intent ─────────────────────────────────────

    private fun mxIntent(
        pkg: Pair<String, String>,
        url: String,
        title: String,
        subtitle: Uri?,
    ): Intent = Intent(Intent.ACTION_VIEW).apply {
        setPackage(pkg.first)
        setClassName(pkg.first, pkg.second)
        data = Uri.parse(url)
        putExtra("title", title)
        subtitle?.let {
            val parcels = arrayOf<Parcelable>(it)
            putExtra("subs", parcels)
            putExtra("subs.enable", parcels)
        }
    }

    private fun reexIntent(
        pkg: Pair<String, String>,
        req: PlayRequest,
        headers: Map<String, String>,
        title: String,
        subtitle: Uri?,
    ): Intent = Intent(Intent.ACTION_VIEW).apply {
        setPackage(pkg.first)
        setClassName(pkg.first, pkg.second)
        data = Uri.parse(req.url)
        putExtra("title", title)
        putExtra("name", title)
        putExtra("reex.extra.title", title)
        if (headers.isNotEmpty()) {
            val json = JSONObject()
            headers.forEach { (k, v) -> json.put(k, v.trim()) }
            putExtra("reex.extra.http_header", json.toString())
        }
        subtitle?.let { putExtra("reex.extra.subtitle", it.toString()) }
    }

    private fun kodiIntent(
        pkg: Pair<String, String>,
        url: String,
        title: String,
        subtitle: Uri?,
    ): Intent = Intent(Intent.ACTION_VIEW).apply {
        setPackage(pkg.first)
        setClassName(pkg.first, pkg.second)
        data = Uri.parse(url)
        putExtra("title", title)
        putExtra("name", title)
        subtitle?.let { putExtra("subs", it.toString()) }
    }

    private fun vlcIntent(
        pkg: Pair<String, String>,
        url: String,
        title: String,
        subtitle: Uri?,
        progressMs: Long,
    ): Intent = Intent(Intent.ACTION_VIEW).apply {
        setPackage(pkg.first)
        setClassName(pkg.first, pkg.second)
        setDataAndTypeAndNormalize(Uri.parse(url), "video/*")
        putExtra("title", title)
        subtitle?.let { putExtra("subtitles_location", it.toString()) }
        if (progressMs > 0) {
            putExtra("from_start", false)
            // TVBox 原实现直接传毫秒（VLC 的 EXTRA_POSITION 也是 long 毫秒）
            putExtra("position", progressMs)
        }
    }

    // ── 工具 ────────────────────────────────────────────────

    /** 与内置播放器一致：请求头缺 UA 补默认值，缺 Referer 补站点地址。 */
    private fun buildHeaders(req: PlayRequest): Map<String, String> {
        val headers = LinkedHashMap(req.headers)
        if (headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
            headers["User-Agent"] = req.userAgent
                ?: "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 Chrome/124.0"
        }
        req.referer?.let { ref ->
            if (headers.keys.none { it.equals("Referer", ignoreCase = true) }) headers["Referer"] = ref
        }
        return headers
    }

    /** TVBox 约定：`url|k=v&k=v`，值做 URL 编码。 */
    private fun withHeaders(url: String, headers: Map<String, String>): String {
        if (headers.isEmpty()) return url
        val query = headers.entries.joinToString("&") { (k, v) ->
            "$k=" + URLEncoder.encode(v, "UTF-8")
        }
        return "$url|$query"
    }

    private fun resolve(context: Context, type: Int): Pair<String, String>? =
        TARGETS.firstOrNull { it.type == type }?.packages?.firstOrNull { (pkg, _) ->
            try {
                context.packageManager.getApplicationInfo(pkg, 0).enabled
            } catch (_: PackageManager.NameNotFoundException) {
                false
            }
        }

    private fun Context.findActivity(): Activity? {
        var ctx: Context? = this
        while (ctx is ContextWrapper) {
            if (ctx is Activity) return ctx
            ctx = ctx.baseContext
        }
        return null
    }
}
