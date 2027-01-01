package com.catclaw.video.data.prefs

import android.content.Context

/**
 * 轻量本地设置（SharedPreferences）。
 *
 * <p>只放「UI 需要即时读写」的小配置，不进数据库：播放开关、搜索历史、直播源地址。
 * 主题色单独由 `ThemeState` 管理，但共用同一个 prefs 文件。</p>
 */
object Prefs {

    private const val NAME = "catclaw_prefs"

    private fun sp(context: Context) =
        context.getSharedPreferences(NAME, Context.MODE_PRIVATE)

    // ── 播放 ──────────────────────────────────────────────

    fun autoSwitch(context: Context): Boolean = sp(context).getBoolean("play.autoSwitch", true)

    fun setAutoSwitch(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("play.autoSwitch", value).apply()

    fun autoNext(context: Context): Boolean = sp(context).getBoolean("play.autoNext", true)

    fun setAutoNext(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("play.autoNext", value).apply()

    fun danmaku(context: Context): Boolean = sp(context).getBoolean("play.danmaku", true)

    fun setDanmaku(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("play.danmaku", value).apply()

    /** 自定义弹幕搜索接口；空 = 跟随订阅 / 内置。 */
    fun danmakuApi(context: Context): String =
        sp(context).getString("danmaku.api", "").orEmpty()

    fun setDanmakuApi(context: Context, value: String) =
        sp(context).edit().putString("danmaku.api", value.trim()).apply()

    /** 强制使用内置弹幕接口（忽略自定义与订阅）。 */
    fun danmakuUseDefault(context: Context): Boolean =
        sp(context).getBoolean("danmaku.useDefault", false)

    fun setDanmakuUseDefault(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("danmaku.useDefault", value).apply()

    /** 弹幕屏蔽词：每行一条，/正则/ 写法可用；点播 / 直播弹幕共用。 */
    fun danmakuBlockWords(context: Context): List<String> = readList(context, "danmaku.blockWords")

    fun setDanmakuBlockWords(context: Context, words: List<String>) {
        val clean = words.map { it.trim() }.filter { it.isNotEmpty() }.distinct().take(200)
        writeList(context, "danmaku.blockWords", clean)
    }

    /** 播放倍速；1.0 为常速，播放页选过之后下次进入沿用。 */
    fun playbackSpeed(context: Context): Float = sp(context).getFloat("play.speed", 1f)

    fun setPlaybackSpeed(context: Context, value: Float) =
        sp(context).edit().putFloat("play.speed", value).apply()

    /** 画面比例：0 适应 / 1 填充（裁切）/ 2 拉伸。 */
    fun resizeMode(context: Context): Int = sp(context).getInt("play.resizeMode", 0)

    fun setResizeMode(context: Context, value: Int) =
        sp(context).edit().putInt("play.resizeMode", value).apply()

    /** 软件解码：硬件解码花屏 / 不支持时开启，下一次起播生效。 */
    fun softwareDecode(context: Context): Boolean =
        sp(context).getBoolean("play.softwareDecode", false)

    fun setSoftwareDecode(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("play.softwareDecode", value).apply()

    /** 渲染方式（TVBox PLAY_RENDER）：true = TextureView，false = SurfaceView。 */
    fun renderTexture(context: Context): Boolean =
        sp(context).getBoolean("play.renderTexture", false)

    fun setRenderTexture(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("play.renderTexture", value).apply()

    /** 搜索视图（TVBox SEARCH_VIEW）：true = 缩略图网格，false = 列表。 */
    fun searchGridView(context: Context): Boolean =
        sp(context).getBoolean("search.gridView", false)

    fun setSearchGridView(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("search.gridView", value).apply()

    /** 详情页预览（TVBox SHOW_PREVIEW）：false 时详情页不显示内嵌播放器。 */
    fun showPreview(context: Context): Boolean =
        sp(context).getBoolean("detail.showPreview", true)

    fun setShowPreview(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("detail.showPreview", value).apply()

    /** 收藏/历史在当前源失效时，详情加载失败后自动跨当前订阅的可搜站点找回。默认关闭，避免同名误切。 */
    fun autoCrossSource(context: Context): Boolean =
        sp(context).getBoolean("detail.autoCrossSource", false)

    fun setAutoCrossSource(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("detail.autoCrossSource", value).apply()

    /**
     * 直播信息叠加（TVBox LIVE_SHOW_TIME / LIVE_SHOW_NET_SPEED / LIVE_SHOW_RESOLUTION）。
     * 新版直播播放页默认展示时钟 / 网速 / 分辨率（仍可在播放设置或全局设置里关闭；
     * 显式存过 false 的老用户保持关闭）。
     */
    fun liveShowTime(context: Context): Boolean = sp(context).getBoolean("live.showTime", true)

    fun setLiveShowTime(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.showTime", value).apply()

    fun liveShowSpeed(context: Context): Boolean = sp(context).getBoolean("live.showSpeed", true)

    fun setLiveShowSpeed(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.showSpeed", value).apply()

    fun liveShowResolution(context: Context): Boolean =
        sp(context).getBoolean("live.showResolution", true)

    fun setLiveShowResolution(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.showResolution", value).apply()

    /** 启动默认页（TVBox DEFAULT_LOAD_LIVE）：true = 下次启动进入直播标签。 */
    fun startupLive(context: Context): Boolean = sp(context).getBoolean("app.startupLive", false)

    fun setStartupLive(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("app.startupLive", value).apply()

    /** 观看记录数量选项（TVBox HISTORY_NUM）：0=30、1=50、2=100 条。 */
    fun historyNumIndex(context: Context): Int =
        sp(context).getInt("history.numIndex", 0).coerceIn(0, 2)

    fun setHistoryNumIndex(context: Context, value: Int) =
        sp(context).edit().putInt("history.numIndex", value.coerceIn(0, 2)).apply()

    /** 观看记录条数上限，与 TVBox HistoryHelper.getHisNum 对齐。 */
    fun historyLimit(context: Context): Int = when (historyNumIndex(context)) {
        1 -> 50
        2 -> 100
        else -> 30
    }

    /** 历史合并（TVBox HISTORY_MERGE）：同名影片只保留最近观看的一条。 */
    fun historyMerge(context: Context): Boolean =
        sp(context).getBoolean("history.merge", false)

    fun setHistoryMerge(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("history.merge", value).apply()

    /** 可选 TMDB v3 API Key：为空时只用豆瓣资料补全。 */
    fun tmdbApiKey(context: Context): String =
        sp(context).getString("tmdb.apiKey", "").orEmpty()

    fun setTmdbApiKey(context: Context, value: String) =
        sp(context).edit().putString("tmdb.apiKey", value.trim()).apply()

    /** WebDAV 配置云备份（坚果云 / Nextcloud / Alist 等）。 */
    fun webDavUrl(context: Context): String =
        sp(context).getString("webdav.url", "").orEmpty()

    fun setWebDavUrl(context: Context, value: String) =
        sp(context).edit().putString("webdav.url", value.trim()).apply()

    fun webDavUser(context: Context): String =
        sp(context).getString("webdav.user", "").orEmpty()

    fun setWebDavUser(context: Context, value: String) =
        sp(context).edit().putString("webdav.user", value.trim()).apply()

    fun webDavPassword(context: Context): String =
        sp(context).getString("webdav.password", "").orEmpty()

    fun setWebDavPassword(context: Context, value: String) =
        sp(context).edit().putString("webdav.password", value).apply()

    /**
     * 默认播放器（TVBox `play_type`）：2=内置 Exo、10=MX、11=Reex、12=Kodi、14=VLC。
     * 1/0/-1 一律归一为内置，见 [com.catclaw.video.data.player.ThirdPartyPlayer.normalize]。
     */
    fun playerType(context: Context): Int = sp(context).getInt("play.type", 2)

    fun setPlayerType(context: Context, value: Int) =
        sp(context).edit().putInt("play.type", value).apply()

    /** 附近TVBox 设备地址（host:port），空 = 未配置（TVBox `REMOTE_TVBOX`）。 */
    fun remoteTvBox(context: Context): String =
        sp(context).getString("play.remoteTvBox", "").orEmpty()

    fun setRemoteTvBox(context: Context, host: String) =
        sp(context).edit().putString("play.remoteTvBox", host.trim()).apply()

    /** 首页推荐模式：0=豆瓣热播、1=数据源推荐、2=观看历史（TVBox HOME_REC）。 */
    fun homeRec(context: Context): Int = sp(context).getInt("home.rec", 1)

    fun setHomeRec(context: Context, value: Int) =
        sp(context).edit().putInt("home.rec", value.coerceIn(0, 2)).apply()

    /** 参与搜索的站点 key；空 = 全部可搜索站点（TVBox SOURCES_FOR_SEARCH）。 */
    fun searchSiteKeys(context: Context): Set<String> =
        sp(context).getString("search.siteKeys", "").orEmpty()
            .split(',')
            .filter { it.isNotBlank() }
            .toSet()

    fun setSearchSiteKeys(context: Context, keys: Set<String>) =
        sp(context).edit().putString("search.siteKeys", keys.joinToString(",")).apply()

    /** 字幕字号倍率（相对播放器默认字号），0.8 ~ 2.0。 */
    fun subtitleScale(context: Context): Float =
        sp(context).getFloat("play.subtitleScale", 1f)

    fun setSubtitleScale(context: Context, value: Float) =
        sp(context).edit().putFloat("play.subtitleScale", value).apply()

    /** 字幕底部留白比例，0 ~ 0.8：越大字幕越靠上（对齐 TVBox 字幕上移到 80%）。 */
    fun subtitlePosition(context: Context): Float =
        sp(context).getFloat("play.subtitlePosition", 0f)

    fun setSubtitlePosition(context: Context, value: Float) =
        sp(context).edit().putFloat("play.subtitlePosition", value).apply()

    /** 字幕样式：0 = 经典白字黑边，1 = 高亮黄字黑边（TVBox 字幕样式一/二）。 */
    fun subtitleStyle(context: Context): Int = sp(context).getInt("play.subtitleStyle", 0)

    fun setSubtitleStyle(context: Context, value: Int) =
        sp(context).edit().putInt("play.subtitleStyle", value).apply()

    /** 字幕时间轴偏移毫秒（正 = 延后显示；TVBox `SUBTITLE_TIME_DELAY`）。 */
    fun subtitleDelayMs(context: Context): Int = sp(context).getInt("play.subtitleDelayMs", 0)

    fun setSubtitleDelayMs(context: Context, value: Int) =
        sp(context).edit().putInt("play.subtitleDelayMs", value).apply()

    // ── 搜索历史 ──────────────────────────────────────────

    fun searchHistory(context: Context): List<String> = readList(context, "search.history")

    fun addSearchHistory(context: Context, keyword: String) {
        val q = keyword.trim()
        if (q.isEmpty()) return
        val next = (listOf(q) + searchHistory(context).filter { it != q }).take(8)
        writeList(context, "search.history", next)
    }

    fun removeSearchHistory(context: Context, keyword: String) {
        writeList(context, "search.history", searchHistory(context).filter { it != keyword })
    }

    fun clearSearchHistory(context: Context) {
        writeList(context, "search.history", emptyList())
    }

    // ── 站点选择 ──────────────────────────────────────────

    /** 上次使用的站点 key；重启后据此恢复，而不是永远回到第一个站点。 */
    fun siteKey(context: Context): String? =
        sp(context).getString("site.key", null)?.takeIf { it.isNotBlank() }

    fun setSiteKey(context: Context, key: String) =
        sp(context).edit().putString("site.key", key).apply()

    // ── 直播源 ────────────────────────────────────────────

    fun liveUrls(context: Context): List<String> = readList(context, "live.urls")

    /**
     * 上次选择的直播源 URL：再次进直播页 / 重启应用时优先恢复它，
     * 不再永远回到 `live.urls` 的第一个源（老用户没有该偏好时回退第一个）。
     */
    fun liveActiveUrl(context: Context): String? =
        sp(context).getString("live.activeUrl", null)?.takeIf { it.isNotBlank() }

    fun setLiveActiveUrl(context: Context, url: String?) {
        val editor = sp(context).edit()
        val value = url?.trim().orEmpty()
        if (value.isEmpty()) editor.remove("live.activeUrl") else editor.putString("live.activeUrl", value)
        editor.apply()
    }

    /** 上次是否选择「全部源（合并）」；单个源时始终按单源处理。 */
    fun liveMergeAll(context: Context): Boolean =
        sp(context).getBoolean("live.mergeAll", false)

    fun setLiveMergeAll(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.mergeAll", value).apply()

    fun addLiveUrl(context: Context, url: String) {
        val value = url.trim()
        if (value.isEmpty()) return
        writeList(context, "live.urls", (listOf(value) + liveUrls(context).filter { it != value }).take(10))
    }

    fun removeLiveUrl(context: Context, url: String) {
        writeList(context, "live.urls", liveUrls(context).filter { it != url })
    }

    /** EPG 模板覆盖；空字符串 = 跟随订阅声明的模板 / 内置默认接口。 */
    fun epgUrl(context: Context): String = sp(context).getString("live.epg", "").orEmpty()

    fun setEpgUrl(context: Context, value: String) =
        sp(context).edit().putString("live.epg", value.trim()).apply()

    /** 上次播放的频道名（TVBox `LIVE_CHANNEL`）：下次进直播页优先选中。 */
    fun liveLastChannel(context: Context): String =
        sp(context).getString("live.lastChannel", "").orEmpty()

    fun setLiveLastChannel(context: Context, name: String) =
        sp(context).edit().putString("live.lastChannel", name).apply()

    /** 直播上下键反转（TVBox `LIVE_CHANNEL_REVERSE`）。 */
    fun liveChannelReverse(context: Context): Boolean =
        sp(context).getBoolean("live.channelReverse", false)

    fun setLiveChannelReverse(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.channelReverse", value).apply()

    /** 直播跨分组换台（TVBox `LIVE_CROSS_GROUP`）：分组边界上下键跳到相邻分组。 */
    fun liveCrossGroup(context: Context): Boolean =
        sp(context).getBoolean("live.crossGroup", false)

    fun setLiveCrossGroup(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("live.crossGroup", value).apply()

    /** 直播超时换源（TVBox `LIVE_CONNECT_TIMEOUT`）：0..5 → 5/10/15/20/25/30 秒。 */
    fun liveConnectTimeoutIndex(context: Context): Int =
        sp(context).getInt("live.connectTimeout", 1).coerceIn(0, 5)

    fun setLiveConnectTimeoutIndex(context: Context, value: Int) =
        sp(context).edit().putInt("live.connectTimeout", value.coerceIn(0, 5)).apply()

    /** 直播准备/缓冲超过该秒数仍未出画面时自动换源。 */
    fun liveConnectTimeoutSeconds(context: Context): Int =
        (liveConnectTimeoutIndex(context) + 1) * 5

    // ── 诊断日志 ──────────────────────────────────────────

    /** 诊断日志落盘开关（默认关）；关闭时仍然打 logcat 与内存环形缓冲。 */
    fun diagnosticLogEnabled(context: Context): Boolean =
        sp(context).getBoolean("diagnostic.enabled", false)

    fun setDiagnosticLogEnabled(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("diagnostic.enabled", value).apply()

    // ── 订阅加载安全模式 ──────────────────────────────────

    /** 加载订阅前写入；正常加载完成后延迟清除。进程被杀时残留，下次启动跳过恢复。 */
    fun subscriptionLoadGuard(context: Context): String? =
        sp(context).getString("subscription.loadGuard", null)

    fun setSubscriptionLoadGuard(context: Context, value: String) {
        // 用 commit 而不是 apply：要在下一次原生崩溃前尽量确保已落盘
        sp(context).edit().putString("subscription.loadGuard", value).commit()
    }

    fun clearSubscriptionLoadGuard(context: Context, expected: String? = null) {
        val current = subscriptionLoadGuard(context)
        if (expected == null || current == expected) {
            sp(context).edit().remove("subscription.loadGuard").commit()
        }
    }

    // ── 直播收藏 ──────────────────────────────────────────

    fun liveFavorites(context: Context): List<String> = readList(context, "live.favorites")

    fun isLiveFavorite(context: Context, key: String): Boolean = key in liveFavorites(context)

    /** 切换收藏，返回切换后是否已收藏。 */
    fun toggleLiveFavorite(context: Context, key: String): Boolean {
        val current = liveFavorites(context)
        val exists = key in current
        val next = if (exists) current - key else listOf(key) + current
        writeList(context, "live.favorites", next)
        return !exists
    }

    // ── 弹幕样式 ──────────────────────────────────────────

    /** 字号倍率：0.7 ~ 1.6。 */
    fun danmakuFontScale(context: Context): Float =
        sp(context).getFloat("danmaku.fontScale", 1f)

    fun setDanmakuFontScale(context: Context, value: Float) =
        sp(context).edit().putFloat("danmaku.fontScale", value).apply()

    /** 不透明度：0.2 ~ 1.0。 */
    fun danmakuOpacity(context: Context): Float =
        sp(context).getFloat("danmaku.opacity", 1f)

    fun setDanmakuOpacity(context: Context, value: Float) =
        sp(context).edit().putFloat("danmaku.opacity", value).apply()

    /** 一条弹幕划过屏幕的时长（秒）：4 ~ 12。 */
    fun danmakuDuration(context: Context): Float =
        sp(context).getFloat("danmaku.duration", 8f)

    fun setDanmakuDuration(context: Context, value: Float) =
        sp(context).edit().putFloat("danmaku.duration", value).apply()

    fun danmakuShowScroll(context: Context): Boolean =
        sp(context).getBoolean("danmaku.scroll", true)

    fun setDanmakuShowScroll(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("danmaku.scroll", value).apply()

    fun danmakuShowTop(context: Context): Boolean =
        sp(context).getBoolean("danmaku.top", true)

    fun setDanmakuShowTop(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("danmaku.top", value).apply()

    fun danmakuShowBottom(context: Context): Boolean =
        sp(context).getBoolean("danmaku.bottom", true)

    fun setDanmakuShowBottom(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("danmaku.bottom", value).apply()

    // ── 外挂字幕 ──────────────────────────────────────────

    /** 按影片（sourceKey#itemId）记住用户选的外挂字幕文件。 */
    fun subtitleUri(context: Context, videoKey: String): String? =
        sp(context).getString("subtitle.$videoKey", null)?.takeIf { it.isNotBlank() }

    fun setSubtitleUri(context: Context, videoKey: String, uri: String?) {
        val editor = sp(context).edit()
        if (uri.isNullOrBlank()) editor.remove("subtitle.$videoKey") else editor.putString("subtitle.$videoKey", uri)
        editor.apply()
    }

    // ── 按影片记忆的播放器配置（TVBox playerCfg 的 sc / sp） ────

    /** 该影片上次的画面比例；null = 没设置过，用全局默认。 */
    fun videoResizeMode(context: Context, videoKey: String): Int? {
        val key = "play.resize.$videoKey"
        val sp = sp(context)
        return if (sp.contains(key)) sp.getInt(key, 0) else null
    }

    fun setVideoResizeMode(context: Context, videoKey: String, value: Int) {
        sp(context).edit().putInt("play.resize.$videoKey", value).apply()
    }

    /** 该影片上次的倍速；null = 没设置过，用全局默认。 */
    fun videoSpeed(context: Context, videoKey: String): Float? {
        val key = "play.speed.$videoKey"
        val sp = sp(context)
        return if (sp.contains(key)) sp.getFloat(key, 1f) else null
    }

    fun setVideoSpeed(context: Context, videoKey: String, value: Float) {
        sp(context).edit().putFloat("play.speed.$videoKey", value).apply()
    }

    /** 该影片的解码方式（TVBox playerCfg 的 ijk）；null = 用全局默认。 */
    fun videoSoftwareDecode(context: Context, videoKey: String): Boolean? {
        val key = "play.softDecode.$videoKey"
        val sp = sp(context)
        return if (sp.contains(key)) sp.getBoolean(key, false) else null
    }

    fun setVideoSoftwareDecode(context: Context, videoKey: String, value: Boolean) {
        sp(context).edit().putBoolean("play.softDecode.$videoKey", value).apply()
    }

    /** 该影片上次使用的播放器（TVBox playerCfg 的 pl）；null = 跟随站点 / 全局默认。 */
    fun videoPlayerType(context: Context, videoKey: String): Int? {
        val key = "play.type.$videoKey"
        val sp = sp(context)
        return if (sp.contains(key)) sp.getInt(key, 2) else null
    }

    fun setVideoPlayerType(context: Context, videoKey: String, value: Int) {
        sp(context).edit().putInt("play.type.$videoKey", value).apply()
    }

    // ── 片头片尾跳过（TVBox 播放器配置的 st / et） ─────────────

    /** 片头跳过：起播位置不早于该毫秒数（按影片记忆）。 */
    fun skipStartMs(context: Context, videoKey: String): Int =
        sp(context).getInt("skip.start.$videoKey", 0)

    fun setSkipStartMs(context: Context, videoKey: String, value: Int) {
        val editor = sp(context).edit()
        if (value <= 0) editor.remove("skip.start.$videoKey") else editor.putInt("skip.start.$videoKey", value)
        editor.apply()
    }

    /** 片尾跳过：距结尾还剩该毫秒数时自动进入下一集（按影片记忆）。 */
    fun skipEndMs(context: Context, videoKey: String): Int =
        sp(context).getInt("skip.end.$videoKey", 0)

    fun setSkipEndMs(context: Context, videoKey: String, value: Int) {
        val editor = sp(context).edit()
        if (value <= 0) editor.remove("skip.end.$videoKey") else editor.putInt("skip.end.$videoKey", value)
        editor.apply()
    }

    // ── 显示 / 设备形态 ───────────────────────────────────

    /**
     * 设备模式：0=自动 / 1=手机 / 2=电视。
     *
     * <p>决定全屏播放时的屏幕方向：手机按视频横竖切换，电视恒横屏。
     * 取值常量见 `DeviceProfile`，这里不引用它以免 Prefs 与识别逻辑互相依赖。</p>
     */
    fun deviceMode(context: Context): Int = sp(context).getInt("display.deviceMode", 0)

    fun setDeviceMode(context: Context, value: Int) =
        sp(context).edit().putInt("display.deviceMode", value.coerceIn(0, 2)).apply()

    /** 首次启动的「显示方式」引导是否已完成（未完成时先引导、后进主界面）。 */
    fun displayOnboarded(context: Context): Boolean =
        sp(context).getBoolean("display.onboarded", false)

    fun setDisplayOnboarded(context: Context, value: Boolean) =
        sp(context).edit().putBoolean("display.onboarded", value).apply()

    // ── 列表存储（换行分隔，URL 内不会出现换行） ─────────────

    private fun readList(context: Context, key: String): List<String> =
        sp(context).getString(key, "")
            .orEmpty()
            .split('\n')
            .map { it.trim() }
            .filter { it.isNotEmpty() }

    private fun writeList(context: Context, key: String, values: List<String>) {
        sp(context).edit().putString(key, values.joinToString("\n")).apply()
    }
}
