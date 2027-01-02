package com.catclaw.video.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import android.content.res.Configuration
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.staggeredgrid.LazyVerticalStaggeredGrid
import androidx.compose.foundation.lazy.staggeredgrid.StaggeredGridCells
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.OpenInNew
import androidx.compose.material.icons.filled.CastConnected
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.BrightnessAuto
import androidx.compose.material.icons.filled.DarkMode
import androidx.compose.material.icons.filled.LightMode
import androidx.compose.material.icons.filled.DeleteOutline
import androidx.compose.material.icons.filled.Backup
import androidx.compose.material.icons.filled.BugReport
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.History
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Layers
import androidx.compose.material.icons.filled.Link
import androidx.compose.material.icons.filled.LiveTv
import androidx.compose.material.icons.filled.Memory
import androidx.compose.material.icons.filled.Merge
import androidx.compose.material.icons.filled.Palette
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Smartphone
import androidx.compose.material.icons.filled.Preview
import androidx.compose.material.icons.filled.QrCode2
import androidx.compose.material.icons.filled.Replay
import androidx.compose.material.icons.filled.Remove
import androidx.compose.material.icons.filled.Restore
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.Storage
import androidx.compose.material.icons.filled.Subtitles
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material.icons.filled.SwapVert
import androidx.compose.material.icons.filled.Timer
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.danmaku.DanmakuApi
import com.catclaw.video.data.device.DeviceProfile
import com.catclaw.video.data.player.RemoteTvBox
import com.catclaw.video.data.player.ThirdPartyPlayer
import com.catclaw.video.data.transfer.ConfigBackup
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.ui.components.CatClawConfirmDialog
import com.catclaw.video.ui.components.CatClawScreen
import com.catclaw.video.ui.components.CatClawTopBar
import com.catclaw.video.ui.components.DanmakuSettingsDialog
import com.catclaw.video.ui.components.AppUpdateDialog
import com.catclaw.video.ui.components.LocalSnackbar
import com.catclaw.video.ui.components.PrimaryButton
import com.catclaw.video.ui.components.PushDialog
import com.catclaw.video.ui.components.RoundIconButton
import com.catclaw.video.ui.components.focusRing
import com.catclaw.video.ui.components.rememberAppUpdateCenter
import com.catclaw.video.ui.theme.AccentPresets
import com.catclaw.video.ui.theme.CatClaw
import com.catclaw.video.ui.theme.Radius
import com.catclaw.video.ui.theme.Space
import com.catclaw.video.ui.theme.ThemeMode
import com.catclaw.video.ui.theme.ThemeState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.roundToInt

/**
 * 设置：只放真正生效的开关。
 *
 * <p>自动换线 / 自动连播 / 弹幕显示会直接写进播放器读取的偏好；
 * 主题色切换会重算全站令牌，立即生效。</p>
 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun SettingsScreen(
    container: AppContainer,
    onBack: () -> Unit,
    onOpenSources: () -> Unit,
    onOpenLocalFiles: () -> Unit,
    onOpenDiagnosticLog: () -> Unit,
    onOpenAbout: () -> Unit,
) {
    val context = LocalContext.current
    val landscape =
        LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    val snackbar = LocalSnackbar.current
    val scope = rememberCoroutineScope()
    val appUpdate = rememberAppUpdateCenter()
    val sites by container.sites.collectAsStateWithLifecycle()
    val colors = CatClaw.colors

    var autoSwitch by remember { mutableStateOf(Prefs.autoSwitch(context)) }
    var autoNext by remember { mutableStateOf(Prefs.autoNext(context)) }
    var danmaku by remember { mutableStateOf(Prefs.danmaku(context)) }
    var softwareDecode by remember { mutableStateOf(Prefs.softwareDecode(context)) }
    var renderTexture by remember { mutableStateOf(Prefs.renderTexture(context)) }
    var showPreview by remember { mutableStateOf(Prefs.showPreview(context)) }
    var autoCrossSource by remember { mutableStateOf(Prefs.autoCrossSource(context)) }
    var showRenderDialog by remember { mutableStateOf(false) }
    var confirmClearCache by remember { mutableStateOf(false) }
    var showDanmakuSettings by remember { mutableStateOf(false) }
    var showDanmakuApiDialog by remember { mutableStateOf(false) }
    var danmakuApiInput by remember { mutableStateOf(Prefs.danmakuApi(context)) }
    var danmakuUseDefault by remember { mutableStateOf(Prefs.danmakuUseDefault(context)) }
    var showTmdbDialog by remember { mutableStateOf(false) }
    var tmdbKeyInput by remember { mutableStateOf(Prefs.tmdbApiKey(context)) }
    var showWebDavDialog by remember { mutableStateOf(false) }
    var showOfflineDialog by remember { mutableStateOf(false) }
    var webDavUrlInput by remember { mutableStateOf(Prefs.webDavUrl(context)) }
    var webDavUserInput by remember { mutableStateOf(Prefs.webDavUser(context)) }
    var webDavPassInput by remember { mutableStateOf(Prefs.webDavPassword(context)) }
    var showEpgDialog by remember { mutableStateOf(false) }
    var epgInput by remember { mutableStateOf(Prefs.epgUrl(context)) }
    var showPushDialog by remember { mutableStateOf(false) }
    var showSubtitleStyle by remember { mutableStateOf(false) }
    var subtitleScaleInput by remember { mutableFloatStateOf(Prefs.subtitleScale(context)) }
    var subtitlePositionInput by remember { mutableFloatStateOf(Prefs.subtitlePosition(context)) }
    var subtitleStyleInput by remember { mutableIntStateOf(Prefs.subtitleStyle(context)) }
    var showHomeRecDialog by remember { mutableStateOf(false) }
    var homeRecInput by remember { mutableIntStateOf(Prefs.homeRec(context)) }
    var startupLive by remember { mutableStateOf(Prefs.startupLive(context)) }
    var showStartupDialog by remember { mutableStateOf(false) }
    var historyNumIndex by remember { mutableIntStateOf(Prefs.historyNumIndex(context)) }
    var showHistoryNumDialog by remember { mutableStateOf(false) }
    var historyMerge by remember { mutableStateOf(Prefs.historyMerge(context)) }
    var showPlayerDialog by remember { mutableStateOf(false) }
    var playerTypeInput by remember { mutableIntStateOf(Prefs.playerType(context)) }
    var showRemoteDialog by remember { mutableStateOf(false) }
    var remoteHostInput by remember { mutableStateOf(Prefs.remoteTvBox(context)) }
    var remoteHostLabel by remember { mutableStateOf(Prefs.remoteTvBox(context)) }
    var remoteScanning by remember { mutableStateOf(false) }
    var remoteFound by remember { mutableStateOf<List<String>>(emptyList()) }
    var liveChannelReverse by remember { mutableStateOf(Prefs.liveChannelReverse(context)) }
    var liveCrossGroup by remember { mutableStateOf(Prefs.liveCrossGroup(context)) }
    var liveTimeoutIndex by remember { mutableIntStateOf(Prefs.liveConnectTimeoutIndex(context)) }
    var showLiveTimeoutDialog by remember { mutableStateOf(false) }
    var liveShowTime by remember { mutableStateOf(Prefs.liveShowTime(context)) }
    var liveShowSpeed by remember { mutableStateOf(Prefs.liveShowSpeed(context)) }
    var liveShowResolution by remember { mutableStateOf(Prefs.liveShowResolution(context)) }
    var showLiveInfoDialog by remember { mutableStateOf(false) }
    var showThemeModeDialog by remember { mutableStateOf(false) }
    var deviceModeInput by remember { mutableIntStateOf(Prefs.deviceMode(context)) }
    var showDeviceModeDialog by remember { mutableStateOf(false) }

    // 导出：SAF 让用户自选保存位置
    val exportLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("application/json")
    ) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    val json = ConfigBackup.exportJson(context)
                    context.contentResolver.openOutputStream(uri)?.use { out ->
                        out.write(json.toByteArray())
                    } ?: error("无法写入所选文件")
                }
            }
            result.fold(
                onSuccess = { snackbar.show("配置已导出") },
                onFailure = { snackbar.show("导出失败：${it.message}") },
            )
        }
    }

    // 恢复：读取 JSON 后合并导入，并刷新订阅与页面开关
    val importLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    val text = context.contentResolver.openInputStream(uri)
                        ?.bufferedReader()?.use { it.readText() }
                        ?: error("无法读取所选文件")
                    ConfigBackup.importJson(context, text).getOrThrow()
                }
            }
            result.fold(
                onSuccess = { count ->
                    container.refreshSavedSubscriptions()
                    val latest = container.savedSubscriptions.value.firstOrNull()?.url
                    // 本机还没有站点时顺手加载最近一条订阅，恢复后直接能看
                    if (container.sites.value.isEmpty() && latest != null) {
                        runCatching { container.loadSubscription(latest) }
                    }
                    autoSwitch = Prefs.autoSwitch(context)
                    autoNext = Prefs.autoNext(context)
                    danmaku = Prefs.danmaku(context)
                    playerTypeInput = Prefs.playerType(context)
                    remoteHostLabel = Prefs.remoteTvBox(context)
                    startupLive = Prefs.startupLive(context)
                    historyNumIndex = Prefs.historyNumIndex(context)
                    historyMerge = Prefs.historyMerge(context)
                    liveCrossGroup = Prefs.liveCrossGroup(context)
                    liveTimeoutIndex = Prefs.liveConnectTimeoutIndex(context)
                    snackbar.show("已恢复 $count 条配置")
                },
                onFailure = { snackbar.show("恢复失败：${it.message}") },
            )
        }
    }

    CatClawScreen(
        topBar = {
            CatClawTopBar(
                title = "设置",
                subtitle = "SETTINGS",
                onBack = onBack,
            )
        },
    ) {
        Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            LazyVerticalStaggeredGrid(
                columns = StaggeredGridCells.Fixed(if (landscape) 2 else 1),
                modifier = if (landscape) {
                    Modifier.fillMaxSize()
                } else {
                    Modifier.widthIn(max = 760.dp).fillMaxSize()
                },
                contentPadding = PaddingValues(
                    start = Space.screenH,
                    end = Space.screenH,
                    bottom = Space.xxl,
                ),
                horizontalArrangement = Arrangement.spacedBy(Space.lg),
                verticalItemSpacing = Space.lg,
            ) {
                item(key = "home") {
                    SettingsGroup(title = "首页") {
                        SettingRow(
                            icon = Icons.Default.Home,
                            title = "推荐内容",
                            desc = "首页推荐区展示豆瓣热播、数据源推荐或观看历史",
                            right = { SettingValue(homeRecName(homeRecInput)) },
                            onClick = {
                                homeRecInput = Prefs.homeRec(context)
                                showHomeRecDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.LiveTv,
                            title = "启动默认页",
                            desc = "下次启动直接进入直播或点播首页",
                            right = { SettingValue(if (startupLive) "直播" else "点播") },
                            onClick = { showStartupDialog = true },
                        )
                        SettingRow(
                            icon = Icons.Default.History,
                            title = "观看记录数量",
                            desc = "超出上限时自动淘汰最旧的记录",
                            right = { SettingValue(historyNumName(historyNumIndex)) },
                            onClick = { showHistoryNumDialog = true },
                        )
                        SettingRow(
                            icon = Icons.Default.Merge,
                            title = "历史合并",
                            desc = "同名影片只保留最近观看的一条，多站点不重复",
                            right = {
                                CatClawSwitch(checked = historyMerge) {
                                    historyMerge = it
                                    Prefs.setHistoryMerge(context, it)
                                    snackbar.show(if (it) "已开启历史合并" else "已关闭历史合并")
                                }
                            },
                            onClick = {
                                historyMerge = !historyMerge
                                Prefs.setHistoryMerge(context, historyMerge)
                            },
                        )
                    }
                }

                item(key = "display") {
                    SettingsGroup(title = "显示") {
                        SettingRow(
                            icon = Icons.Default.Smartphone,
                            title = "设备设置",
                            desc = "全屏播放时怎么转屏：手机按视频横竖切换，电视始终横屏",
                            right = { SettingValue(DeviceProfile.currentLabel(context)) },
                            onClick = {
                                deviceModeInput = Prefs.deviceMode(context)
                                showDeviceModeDialog = true
                            },
                        )
                    }
                }

                item(key = "play") {
                    SettingsGroup(title = "播放") {
                        SettingRow(
                            icon = Icons.AutoMirrored.Filled.OpenInNew,
                            title = "默认播放器",
                            desc = "内置播放器，或已安装的 MX / Reex / Kodi / VLC",
                            right = {
                                SettingValue(ThirdPartyPlayer.name(playerTypeInput))
                            },
                            onClick = {
                                playerTypeInput = Prefs.playerType(context)
                                showPlayerDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Layers,
                            title = "渲染方式",
                            desc = "TextureView 兼容性好，SurfaceView 性能优先",
                            right = {
                                SettingValue(if (renderTexture) "TextureView" else "SurfaceView")
                            },
                            onClick = { showRenderDialog = true },
                        )
                        SettingRow(
                            icon = Icons.Default.CastConnected,
                            title = "远程TVBox",
                            desc = "推送到同一 Wi-Fi 下的 TVBox / 猫爪影视",
                            right = {
                                SettingValue(remoteHostLabel.ifBlank { "未设置" })
                            },
                            onClick = {
                                remoteHostInput = Prefs.remoteTvBox(context)
                                remoteFound = emptyList()
                                remoteScanning = false
                                showRemoteDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.SwapHoriz,
                            title = "自动换线",
                            desc = "当前线路无法播放时自动切换",
                            right = {
                                CatClawSwitch(checked = autoSwitch) {
                                    autoSwitch = it
                                    Prefs.setAutoSwitch(context, it)
                                    snackbar.show(if (it) "已开启自动换线" else "已关闭自动换线")
                                }
                            },
                            onClick = {
                                autoSwitch = !autoSwitch
                                Prefs.setAutoSwitch(context, autoSwitch)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Preview,
                            title = "详情页预览",
                            desc = "在影片详情页顶部显示试看播放器",
                            right = {
                                CatClawSwitch(checked = showPreview) {
                                    showPreview = it
                                    Prefs.setShowPreview(context, it)
                                }
                            },
                            onClick = {
                                showPreview = !showPreview
                                Prefs.setShowPreview(context, showPreview)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.SwapHoriz,
                            title = "失效自动跨源找回",
                            desc = "收藏或历史在当前源失效时，自动搜索当前订阅里的同名影片",
                            right = {
                                CatClawSwitch(checked = autoCrossSource) {
                                    autoCrossSource = it
                                    Prefs.setAutoCrossSource(context, it)
                                    snackbar.show(if (it) "已开启自动跨源找回" else "已关闭自动跨源找回")
                                }
                            },
                            onClick = {
                                autoCrossSource = !autoCrossSource
                                Prefs.setAutoCrossSource(context, autoCrossSource)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.PlayArrow,
                            title = "自动连播",
                            desc = "一集结束后自动播放下一集",
                            right = {
                                CatClawSwitch(checked = autoNext) {
                                    autoNext = it
                                    Prefs.setAutoNext(context, it)
                                    snackbar.show(if (it) "已开启自动连播" else "已关闭自动连播")
                                }
                            },
                            onClick = {
                                autoNext = !autoNext
                                Prefs.setAutoNext(context, autoNext)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Subtitles,
                            title = "弹幕显示",
                            desc = "播放页默认开启弹幕",
                            right = {
                                CatClawSwitch(checked = danmaku) {
                                    danmaku = it
                                    Prefs.setDanmaku(context, it)
                                }
                            },
                            onClick = {
                                danmaku = !danmaku
                                Prefs.setDanmaku(context, danmaku)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Tune,
                            title = "弹幕样式",
                            desc = "字号、透明度、速度与显示区域",
                            right = { SettingValue("调整") },
                            onClick = { showDanmakuSettings = true },
                        )
                        SettingRow(
                            icon = Icons.Default.Subtitles,
                            title = "字幕样式",
                            desc = "字号、位置与配色（播放页字幕弹窗也能实时调）",
                            right = { SettingValue("调整") },
                            onClick = {
                                subtitleScaleInput = Prefs.subtitleScale(context)
                                subtitlePositionInput = Prefs.subtitlePosition(context)
                                subtitleStyleInput = Prefs.subtitleStyle(context)
                                showSubtitleStyle = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Link,
                            title = "弹幕接口",
                            desc = when {
                                Prefs.danmakuUseDefault(context) -> "内置弹弹play 接口"
                                Prefs.danmakuApi(context).isNotBlank() -> Prefs.danmakuApi(context)
                                !container.danmakuTemplate.isNullOrBlank() -> "跟随订阅"
                                else -> "内置弹弹play 接口"
                            },
                            right = { SettingValue("修改") },
                            onClick = {
                                danmakuApiInput = Prefs.danmakuApi(context)
                                danmakuUseDefault = Prefs.danmakuUseDefault(context)
                                showDanmakuApiDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Info,
                            title = "TMDB 资料补全",
                            desc = if (Prefs.tmdbApiKey(context).isBlank()) "未启用（可选 API Key）；默认使用豆瓣公开接口"
                                   else "已启用：豆瓣缺失时回退 TMDB",
                            right = { SettingValue("修改") },
                            onClick = {
                                tmdbKeyInput = Prefs.tmdbApiKey(context)
                                showTmdbDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.FolderOpen,
                            title = "离线下载",
                            desc = "查看离线任务进度、重试或播放已完成视频",
                            right = { SettingValue("管理") },
                            onClick = {
                                com.catclaw.video.data.offline.OfflineDownloadManager.load(context)
                                showOfflineDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Backup,
                            title = "WebDAV 配置云备份",
                            desc = if (Prefs.webDavUrl(context).isBlank()) "未配置；可上传 / 恢复订阅、历史与设置"
                                   else Prefs.webDavUrl(context),
                            right = { SettingValue("管理") },
                            onClick = {
                                webDavUrlInput = Prefs.webDavUrl(context)
                                webDavUserInput = Prefs.webDavUser(context)
                                webDavPassInput = Prefs.webDavPassword(context)
                                showWebDavDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Memory,
                            title = "软件解码",
                            desc = "硬件解码花屏或不支持时开启，下一集生效",
                            right = {
                                CatClawSwitch(checked = softwareDecode) {
                                    softwareDecode = it
                                    Prefs.setSoftwareDecode(context, it)
                                    snackbar.show(if (it) "已切换为软件解码" else "已恢复优先硬解")
                                }
                            },
                            onClick = {
                                softwareDecode = !softwareDecode
                                Prefs.setSoftwareDecode(context, softwareDecode)
                            },
                        )
                    }
                }

                item(key = "live") {
                    SettingsGroup(title = "直播") {
                        SettingRow(
                            icon = Icons.Default.LiveTv,
                            title = "EPG 节目单地址",
                            desc = epgInput.ifBlank { "跟随订阅 / 内置默认（51zmt）" },
                            right = { SettingValue("修改") },
                            onClick = {
                                epgInput = Prefs.epgUrl(context)
                                showEpgDialog = true
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.SwapVert,
                            title = "上下键反转",
                            desc = "直播页方向键上下切台时反向（对齐 TVBox）",
                            right = {
                                CatClawSwitch(checked = liveChannelReverse) {
                                    liveChannelReverse = it
                                    Prefs.setLiveChannelReverse(context, it)
                                    snackbar.show(
                                        if (it) "已反转直播上下键" else "已恢复默认上下键"
                                    )
                                }
                            },
                            onClick = {
                                liveChannelReverse = !liveChannelReverse
                                Prefs.setLiveChannelReverse(context, liveChannelReverse)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.SkipNext,
                            title = "跨分组换台",
                            desc = "分组首尾继续上下切台时跳到相邻分组（对齐 TVBox）",
                            right = {
                                CatClawSwitch(checked = liveCrossGroup) {
                                    liveCrossGroup = it
                                    Prefs.setLiveCrossGroup(context, it)
                                    snackbar.show(
                                        if (it) "已开启跨分组换台" else "已关闭跨分组换台"
                                    )
                                }
                            },
                            onClick = {
                                liveCrossGroup = !liveCrossGroup
                                Prefs.setLiveCrossGroup(context, liveCrossGroup)
                            },
                        )
                        SettingRow(
                            icon = Icons.Default.Timer,
                            title = "超时换源",
                            desc = "直播准备/缓冲超时后自动切换线路，全部失败后换台",
                            right = { SettingValue("${(liveTimeoutIndex + 1) * 5}s") },
                            onClick = { showLiveTimeoutDialog = true },
                        )
                        SettingRow(
                            icon = Icons.Default.Info,
                            title = "直播信息叠加",
                            desc = "直播播放页显示时间、网速、分辨率",
                            right = {
                                SettingValue(
                                    listOfNotNull(
                                        "时间".takeIf { liveShowTime },
                                        "网速".takeIf { liveShowSpeed },
                                        "分辨率".takeIf { liveShowResolution },
                                    ).joinToString("/").ifBlank { "关闭" }
                                )
                            },
                            onClick = { showLiveInfoDialog = true },
                        )
                    }
                }

                item(key = "remote") {
                    SettingsGroup(title = "远程控制") {
                        SettingRow(
                            icon = Icons.Default.QrCode2,
                            title = "站点推送",
                            desc = "手机扫码输入订阅源 / 推片 / 搜索",
                            right = { SettingValue("打开") },
                            onClick = { showPushDialog = true },
                        )
                    }
                }

                item(key = "appearance") {
                    SettingsGroup(title = "外观") {
                        SettingRow(
                            icon = Icons.Default.Palette,
                            title = "主题色",
                            desc = "用于按钮、选中态与高亮",
                            right = {},
                            onClick = null,
                        )
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(start = 12.dp, end = 12.dp, bottom = 12.dp),
                            horizontalArrangement = Arrangement.spacedBy(9.dp),
                        ) {
                            AccentPresets.forEachIndexed { index, preset ->
                                val selected = ThemeState.accentIndex == index
                                Box(
                                    modifier = Modifier
                                        .size(26.dp)
                                        .clip(RoundedCornerShape(Radius.pill))
                                        .background(Brush.linearGradient(listOf(preset.secondary, preset.brand)))
                                        .border(
                                            width = if (selected) 2.dp else 1.dp,
                                            color = if (selected) colors.textPrimary else Color.Black.copy(alpha = 0.35f),
                                            shape = RoundedCornerShape(Radius.pill),
                                        )
                                        .clickable {
                                            ThemeState.set(context, index)
                                            snackbar.show("主题色已切换为「${preset.name}」")
                                        },
                                    contentAlignment = Alignment.Center,
                                ) {
                                    if (selected) {
                                        Icon(
                                            Icons.Default.Check,
                                            contentDescription = null,
                                            tint = colors.onBrand,
                                            modifier = Modifier.size(14.dp),
                                        )
                                    }
                                }
                            }
                        }
                        val themeMode = ThemeState.mode
                        SettingRow(
                            icon = when (themeMode) {
                                ThemeMode.SYSTEM -> Icons.Default.BrightnessAuto
                                ThemeMode.LIGHT -> Icons.Default.LightMode
                                ThemeMode.DARK -> Icons.Default.DarkMode
                            },
                            title = "外观模式",
                            desc = when (themeMode) {
                                ThemeMode.SYSTEM -> "跟随系统深色 / 浅色设置自动切换"
                                ThemeMode.LIGHT -> "明亮纸白界面，适合白天或亮环境"
                                ThemeMode.DARK -> "影院暗色，适合夜间与弱光环境"
                            },
                            right = { SettingValue(themeMode.label) },
                            onClick = { showThemeModeDialog = true },
                        )
                    }
                }

                item(key = "storage") {
                    SettingsGroup(title = "存储与源") {
                        SettingRow(
                            icon = Icons.Default.Storage,
                            title = "源配置",
                            desc = "管理 TVBox / 影视仓 / 猫爪源",
                            right = { SettingValue("${sites.count { it.playable }} 个站点") },
                            onClick = onOpenSources,
                        )
                        SettingRow(
                            icon = Icons.Default.FolderOpen,
                            title = "本地视频",
                            desc = "播放媒体库或系统文件选择器里的视频",
                            right = { SettingValue("打开") },
                            onClick = onOpenLocalFiles,
                        )
                        SettingRow(
                            icon = Icons.Default.DeleteOutline,
                            title = "清除缓存",
                            desc = "封面与播放临时文件",
                            right = { SettingValue("清理") },
                            onClick = { confirmClearCache = true },
                        )
                    }
                }

                item(key = "backup") {
                    SettingsGroup(title = "备份与恢复") {
                        SettingRow(
                            icon = Icons.Default.Backup,
                            title = "导出配置",
                            desc = "订阅、观看记录、收藏与播放偏好",
                            right = { SettingValue("导出") },
                            onClick = { exportLauncher.launch(defaultBackupName()) },
                        )
                        SettingRow(
                            icon = Icons.Default.Restore,
                            title = "恢复配置",
                            desc = "从备份 JSON 合并恢复，不覆盖现有数据",
                            right = { SettingValue("导入") },
                            onClick = { importLauncher.launch(arrayOf("*/*")) },
                        )
                    }
                }

                item(key = "other") {
                    SettingsGroup(title = "其他") {
                        SettingRow(
                            icon = Icons.Default.BugReport,
                            title = "诊断日志",
                            desc = "DEBUG 级别日志：开关、筛选、复制与导出诊断包",
                            right = { SettingValue("查看") },
                            onClick = onOpenDiagnosticLog,
                        )
                        SettingRow(
                            icon = Icons.Default.Replay,
                            title = "检查更新",
                            desc = appUpdate.rowDescription,
                            right = { SettingValue(appUpdate.rowValue) },
                            onClick = { appUpdate.onRowClick() },
                        )
                        SettingRow(
                            icon = Icons.Default.Info,
                            title = "关于猫爪影视",
                            desc = "版本信息、开源许可、交流群与检查更新",
                            right = { SettingValue("") },
                            onClick = onOpenAbout,
                        )
                    }
                }
            }
        }
    }

    if (confirmClearCache) {
        CatClawConfirmDialog(
            title = "清除缓存？",
            message = "将删除封面缓存与播放临时文件，不会影响订阅、收藏与观看记录。",
            confirmText = "清除",
            destructive = true,
            onConfirm = {
                confirmClearCache = false
                scope.launch {
                    withContext(Dispatchers.IO) {
                        runCatching {
                            context.cacheDir.listFiles()?.forEach { it.deleteRecursively() }
                        }
                    }
                    snackbar.show("缓存已清除")
                }
            },
            onDismiss = { confirmClearCache = false },
        )
    }

    AppUpdateDialog(appUpdate)

    if (showPushDialog) {
        PushDialog(container = container, onDismiss = { showPushDialog = false })
    }

    if (showDanmakuSettings) {
        DanmakuSettingsDialog(
            context = context,
            onDismiss = { showDanmakuSettings = false },
        )
    }

    if (showEpgDialog) {
        AlertDialog(
            onDismissRequest = { showEpgDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("EPG 节目单地址") },
            text = {
                OutlinedTextField(
                    value = epgInput,
                    onValueChange = { epgInput = it },
                    modifier = Modifier.fillMaxWidth(),
                    minLines = 2,
                    maxLines = 4,
                    placeholder = {
                        Text(
                            "支持 {name} / {date} 占位符，或 XMLTV 地址；留空则跟随订阅 / 内置默认",
                            style = MaterialTheme.typography.labelSmall,
                        )
                    },
                    textStyle = MaterialTheme.typography.bodySmall,
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    Prefs.setEpgUrl(context, epgInput)
                    showEpgDialog = false
                    snackbar.show("EPG 地址已保存")
                }) {
                    Text("保存", color = CatClaw.colors.brand)
                }
            },
            dismissButton = {
                TextButton(onClick = { showEpgDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showHomeRecDialog) {
        AlertDialog(
            onDismissRequest = { showHomeRecDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("首页推荐") },
            text = {
                Column {
                    listOf(
                        0 to "豆瓣热播",
                        1 to "数据源推荐",
                        2 to "观看历史",
                    ).forEach { (value, label) ->
                        TextButton(
                            onClick = {
                                homeRecInput = value
                                Prefs.setHomeRec(context, value)
                                showHomeRecDialog = false
                                snackbar.show("首页推荐已切换为「$label」")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = label,
                                modifier = Modifier.weight(1f),
                                color = if (homeRecInput == value) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (homeRecInput == value) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { showHomeRecDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showStartupDialog) {
        AlertDialog(
            onDismissRequest = { showStartupDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("启动默认页") },
            text = {
                Column {
                    listOf(false to "点播（首页）", true to "直播").forEach { (value, label) ->
                        TextButton(
                            onClick = {
                                startupLive = value
                                Prefs.setStartupLive(context, value)
                                showStartupDialog = false
                                snackbar.show("下次启动进入$label")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = label,
                                modifier = Modifier.weight(1f),
                                color = if (startupLive == value) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (startupLive == value) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "对齐 TVBox 的「下次进入」设置，重启应用后生效。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showStartupDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showHistoryNumDialog) {
        AlertDialog(
            onDismissRequest = { showHistoryNumDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("观看记录数量") },
            text = {
                Column {
                    listOf(0 to 30, 1 to 50, 2 to 100).forEach { (index, count) ->
                        TextButton(
                            onClick = {
                                historyNumIndex = index
                                Prefs.setHistoryNumIndex(context, index)
                                // 立即按新上限裁剪，旧记录不用等下一次播放才淘汰
                                scope.launch {
                                    withContext(Dispatchers.IO) {
                                        runCatching { container.db.trimHistory(count) }
                                    }
                                }
                                showHistoryNumDialog = false
                                snackbar.show("观看记录最多保留 $count 条")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = "$count 条",
                                modifier = Modifier.weight(1f),
                                color = if (historyNumIndex == index) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (historyNumIndex == index) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "对齐 TVBox 的「保留历史记录数量」，超出后按最旧淘汰。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showHistoryNumDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showDeviceModeDialog) {
        AlertDialog(
            onDismissRequest = { showDeviceModeDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("设备设置") },
            text = {
                Column {
                    listOf(
                        Triple(DeviceProfile.MODE_AUTO, "自动（推荐）", "按分辨率与触屏自动判断"),
                        Triple(DeviceProfile.MODE_PHONE, "手机", "横屏视频全屏转横屏，竖屏短剧保持竖屏"),
                        Triple(DeviceProfile.MODE_TV, "电视", "任何视频全屏都横屏显示"),
                    ).forEach { (mode, name, desc) ->
                        val selected = deviceModeInput == mode
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(Radius.sm))
                                .clickable {
                                    deviceModeInput = mode
                                    Prefs.setDeviceMode(context, mode)
                                    showDeviceModeDialog = false
                                    snackbar.show("显示方式已设为「${DeviceProfile.modeLabel(mode)}」")
                                }
                                .padding(vertical = 8.dp, horizontal = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = name,
                                    color = if (selected) {
                                        CatClaw.colors.brand
                                    } else {
                                        CatClaw.colors.textPrimary
                                    },
                                )
                                Text(
                                    text = desc,
                                    style = MaterialTheme.typography.labelSmall,
                                    color = CatClaw.colors.textTertiary,
                                )
                            }
                            if (selected) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = DeviceProfile.autoSummary(context),
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "手机：全屏时按视频方向自动横竖；电视：全屏锁定横屏。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                    Spacer(Modifier.height(Space.xs))
                    TextButton(
                        onClick = {
                            Prefs.setDisplayOnboarded(context, false)
                            showDeviceModeDialog = false
                            snackbar.show("下次启动会重新显示首次引导")
                        },
                    ) {
                        Text(
                            text = "重新播放首次引导",
                            style = MaterialTheme.typography.labelMedium,
                            color = CatClaw.colors.brand,
                        )
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { showDeviceModeDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showRemoteDialog) {
        AlertDialog(
            onDismissRequest = { showRemoteDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("远程TVBox") },
            text = {
                Column {
                    OutlinedTextField(
                        value = remoteHostInput,
                        onValueChange = { remoteHostInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        singleLine = true,
                        placeholder = {
                            Text(
                                "192.168.1.10:9978",
                                style = MaterialTheme.typography.labelSmall,
                            )
                        },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(Space.xs))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TextButton(
                            onClick = {
                                if (!remoteScanning) {
                                    remoteScanning = true
                                    remoteFound = emptyList()
                                    scope.launch {
                                        val list = runCatching { RemoteTvBox.scan() }
                                            .getOrDefault(emptyList())
                                        remoteFound = list
                                        remoteScanning = false
                                        if (list.isEmpty()) {
                                            snackbar.show("未发现设备，请确认在同一 Wi-Fi 或手动填写地址")
                                        }
                                    }
                                }
                            },
                        ) {
                            Text(
                                if (remoteScanning) "正在扫描…" else "扫描局域网",
                                color = CatClaw.colors.brand,
                            )
                        }
                        Spacer(Modifier.weight(1f))
                        Text(
                            "TVBox 9978 · 猫爪 19978",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.textTertiary,
                        )
                    }
                    remoteFound.forEach { host ->
                        TextButton(
                            onClick = { remoteHostInput = host },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                "· $host",
                                modifier = Modifier.weight(1f),
                                color = CatClaw.colors.textPrimary,
                                style = MaterialTheme.typography.bodySmall,
                            )
                            Text(
                                "选择",
                                color = CatClaw.colors.brand,
                                style = MaterialTheme.typography.labelSmall,
                            )
                        }
                    }
                    if (remoteFound.isNotEmpty()) {
                        Text(
                            "点击设备填入地址，保存后生效",
                            style = MaterialTheme.typography.labelSmall,
                            color = CatClaw.colors.textTertiary,
                        )
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        "手机与电视需在同一 Wi-Fi。远程设备需开启 TVBox 推送服务（9978）或猫爪的手机推送（19978）。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    val raw = remoteHostInput.trim()
                    val host = when {
                        raw.isEmpty() -> ""
                        raw.startsWith("http://") || raw.startsWith("https://") ->
                            raw.substringAfter("://").trimEnd('/')
                        else -> raw
                    }.let { h ->
                        // 只填 IP 时按 TVBox 默认端口处理
                        if (h.isNotEmpty() && !h.contains(':')) "$h:9978" else h
                    }
                    Prefs.setRemoteTvBox(context, host)
                    remoteHostLabel = host
                    showRemoteDialog = false
                    snackbar.show(
                        if (host.isEmpty()) "已清除远程TVBox 设备" else "已保存远程设备 $host"
                    )
                }) {
                    Text("保存", color = CatClaw.colors.brand)
                }
            },
            dismissButton = {
                TextButton(onClick = { showRemoteDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showPlayerDialog) {
        AlertDialog(
            onDismissRequest = { showPlayerDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("默认播放器") },
            text = {
                Column {
                    ThirdPartyPlayer.options(context).forEach { entry ->
                        TextButton(
                            onClick = {
                                if (!entry.installed) {
                                    snackbar.show("未安装「${entry.name}」")
                                } else {
                                    playerTypeInput = entry.type
                                    Prefs.setPlayerType(context, entry.type)
                                    showPlayerDialog = false
                                    snackbar.show(
                                        if (entry.type == ThirdPartyPlayer.INTERNAL) {
                                            "已切换为内置播放器"
                                        } else {
                                            "已切换为 ${entry.name}"
                                        }
                                    )
                                }
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = if (entry.installed) entry.name
                                else "${entry.name}（未安装）",
                                modifier = Modifier.weight(1f),
                                color = when {
                                    !entry.installed -> CatClaw.colors.textTertiary
                                    playerTypeInput == entry.type -> CatClaw.colors.brand
                                    else -> CatClaw.colors.textPrimary
                                },
                            )
                            if (playerTypeInput == entry.type) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "外部播放器需要先在电视上安装；站点若指定了 playerType 则以站点为准。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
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

    if (showRenderDialog) {
        AlertDialog(
            onDismissRequest = { showRenderDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("渲染方式") },
            text = {
                Column {
                    listOf(
                        false to "SurfaceView（性能优先）",
                        true to "TextureView（兼容性好）",
                    ).forEach { (value, label) ->
                        TextButton(
                            onClick = {
                                renderTexture = value
                                Prefs.setRenderTexture(context, value)
                                showRenderDialog = false
                                snackbar.show("渲染方式已切换，重新进入播放页生效")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = label,
                                modifier = Modifier.weight(1f),
                                color = if (renderTexture == value) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (renderTexture == value) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "表面绘制方式，遇到花屏、绿屏或投屏异常时可切换另一种。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showRenderDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showLiveTimeoutDialog) {
        AlertDialog(
            onDismissRequest = { showLiveTimeoutDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("超时换源") },
            text = {
                Column {
                    (0..5).forEach { index ->
                        val seconds = (index + 1) * 5
                        TextButton(
                            onClick = {
                                liveTimeoutIndex = index
                                Prefs.setLiveConnectTimeoutIndex(context, index)
                                showLiveTimeoutDialog = false
                                snackbar.show("直播缓冲超过 ${seconds}s 自动换源")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = "${seconds}s",
                                modifier = Modifier.weight(1f),
                                color = if (liveTimeoutIndex == index) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (liveTimeoutIndex == index) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "对齐 TVBox 的「超时换源」：先切当前频道的其它线路，全部失败后切到下一个频道。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showLiveTimeoutDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showThemeModeDialog) {
        AlertDialog(
            onDismissRequest = { showThemeModeDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("外观模式") },
            text = {
                Column {
                    ThemeMode.entries.forEach { option ->
                        val selected = ThemeState.mode == option
                        TextButton(
                            onClick = {
                                ThemeState.setMode(context, option)
                                showThemeModeDialog = false
                                snackbar.show("外观模式已切换为「${option.label}」")
                            },
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Text(
                                text = option.label,
                                modifier = Modifier.weight(1f),
                                color = if (selected) {
                                    CatClaw.colors.brand
                                } else {
                                    CatClaw.colors.textPrimary
                                },
                            )
                            if (selected) {
                                Icon(
                                    Icons.Default.Check,
                                    contentDescription = null,
                                    tint = CatClaw.colors.brand,
                                )
                            }
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "「跟随系统」会跟随手机深色模式自动切换；播放器与直播画面始终使用深色控制条。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showThemeModeDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showLiveInfoDialog) {
        AlertDialog(
            onDismissRequest = { showLiveInfoDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("直播信息叠加") },
            text = {
                Column {
                    SettingToggleRow("显示时间", liveShowTime) {
                        liveShowTime = it
                        Prefs.setLiveShowTime(context, it)
                    }
                    SettingToggleRow("显示网速", liveShowSpeed) {
                        liveShowSpeed = it
                        Prefs.setLiveShowSpeed(context, it)
                    }
                    SettingToggleRow("显示分辨率", liveShowResolution) {
                        liveShowResolution = it
                        Prefs.setLiveShowResolution(context, it)
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "对齐 TVBox 的直播偏好设置，仅影响直播播放页。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = { showLiveInfoDialog = false }) {
                    Text("完成", color = CatClaw.colors.brand)
                }
            },
        )
    }

    if (showSubtitleStyle) {
        val firstSubtitleFocus = remember { FocusRequester() }
        LaunchedEffect(Unit) {
            delay(120)
            runCatching { firstSubtitleFocus.requestFocus() }
        }
        AlertDialog(
            onDismissRequest = { showSubtitleStyle = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("字幕样式") },
            text = {
                Column {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = "字号 ${(subtitleScaleInput * 100).roundToInt()}%",
                            style = MaterialTheme.typography.bodySmall,
                            color = CatClaw.colors.textPrimary,
                            modifier = Modifier.weight(1f),
                        )
                        RoundIconButton(
                            icon = Icons.Default.Remove,
                            contentDescription = "减小字号",
                            onClick = {
                                subtitleScaleInput = (subtitleScaleInput - 0.05f).coerceIn(0.5f, 2.5f)
                            },
                            size = 30.dp,
                        )
                        Spacer(Modifier.width(Space.xs))
                        RoundIconButton(
                            icon = Icons.Default.Add,
                            contentDescription = "增大字号",
                            onClick = {
                                subtitleScaleInput = (subtitleScaleInput + 0.05f).coerceIn(0.5f, 2.5f)
                            },
                            size = 30.dp,
                            modifier = Modifier.focusRequester(firstSubtitleFocus),
                        )
                    }
                    Slider(
                        value = subtitleScaleInput,
                        onValueChange = { subtitleScaleInput = it },
                        valueRange = 0.5f..2.5f,
                        steps = 19,
                        modifier = Modifier.focusProperties { canFocus = false },
                    )
                    Spacer(Modifier.height(Space.sm))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = "位置 ${(subtitlePositionInput * 100).roundToInt()}%（越大越靠上）",
                            style = MaterialTheme.typography.bodySmall,
                            color = CatClaw.colors.textPrimary,
                            modifier = Modifier.weight(1f),
                        )
                        RoundIconButton(
                            icon = Icons.Default.Remove,
                            contentDescription = "降低字幕位置",
                            onClick = {
                                subtitlePositionInput = (subtitlePositionInput - 0.05f).coerceIn(0f, 0.8f)
                            },
                            size = 30.dp,
                        )
                        Spacer(Modifier.width(Space.xs))
                        RoundIconButton(
                            icon = Icons.Default.Add,
                            contentDescription = "抬高字幕位置",
                            onClick = {
                                subtitlePositionInput = (subtitlePositionInput + 0.05f).coerceIn(0f, 0.8f)
                            },
                            size = 30.dp,
                        )
                    }
                    Slider(
                        value = subtitlePositionInput,
                        onValueChange = { subtitlePositionInput = it },
                        valueRange = 0f..0.8f,
                        steps = 15,
                        modifier = Modifier.focusProperties { canFocus = false },
                    )
                    Spacer(Modifier.height(Space.sm))
                    Text(
                        text = "配色",
                        style = MaterialTheme.typography.bodySmall,
                        color = CatClaw.colors.textPrimary,
                    )
                    Row {
                        TextButton(onClick = { subtitleStyleInput = 0 }) {
                            Text(
                                "经典（白字）",
                                color = if (subtitleStyleInput == 0) CatClaw.colors.brand
                                else CatClaw.colors.textSecondary,
                            )
                        }
                        TextButton(onClick = { subtitleStyleInput = 1 }) {
                            Text(
                                "高亮（黄字）",
                                color = if (subtitleStyleInput == 1) CatClaw.colors.brand
                                else CatClaw.colors.textSecondary,
                            )
                        }
                    }
                    Spacer(Modifier.height(Space.xs))
                    Text(
                        text = "内嵌与外挂字幕都会应用；播放器字幕后弹窗调整会立即生效。",
                        style = MaterialTheme.typography.labelSmall,
                        color = CatClaw.colors.textTertiary,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    Prefs.setSubtitleScale(context, subtitleScaleInput)
                    Prefs.setSubtitlePosition(context, subtitlePositionInput)
                    Prefs.setSubtitleStyle(context, subtitleStyleInput)
                    showSubtitleStyle = false
                    snackbar.show("字幕样式已保存")
                }) {
                    Text("保存", color = CatClaw.colors.brand)
                }
            },
            dismissButton = {
                TextButton(onClick = { showSubtitleStyle = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showOfflineDialog) {
        com.catclaw.video.ui.components.OfflineDownloadsDialog {
            showOfflineDialog = false
        }
    }

    if (showWebDavDialog) {
        AlertDialog(
            onDismissRequest = { showWebDavDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("WebDAV 配置云备份") },
            text = {
                Column {
                    Text(
                        "把订阅、历史、收藏与设置打包上传到 WebDAV；换机后一键恢复。支持坚果云 / Nextcloud / Alist 等标准 WebDAV。",
                        style = MaterialTheme.typography.bodySmall,
                        color = CatClaw.colors.textSecondary,
                    )
                    Spacer(Modifier.height(Space.sm))
                    OutlinedTextField(
                        value = webDavUrlInput,
                        onValueChange = { webDavUrlInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        singleLine = true,
                        placeholder = { Text("WebDAV 地址（https://…）", style = MaterialTheme.typography.labelSmall) },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(Space.xs))
                    OutlinedTextField(
                        value = webDavUserInput,
                        onValueChange = { webDavUserInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        singleLine = true,
                        placeholder = { Text("账号", style = MaterialTheme.typography.labelSmall) },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(Space.xs))
                    OutlinedTextField(
                        value = webDavPassInput,
                        onValueChange = { webDavPassInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        singleLine = true,
                        placeholder = { Text("密码 / 应用专用密码", style = MaterialTheme.typography.labelSmall) },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(Space.sm))
                    Row(horizontalArrangement = Arrangement.spacedBy(Space.xs)) {
                        TextButton(onClick = {
                            Prefs.setWebDavUrl(context, webDavUrlInput)
                            Prefs.setWebDavUser(context, webDavUserInput)
                            Prefs.setWebDavPassword(context, webDavPassInput)
                            scope.launch {
                                val r = withContext(Dispatchers.IO) {
                                    com.catclaw.video.data.transfer.WebDavBackup.test(
                                        webDavUrlInput, webDavUserInput, webDavPassInput,
                                    )
                                }
                                snackbar.show(r.getOrElse { "连接失败：${it.message}" })
                            }
                        }) { Text("测试", color = CatClaw.colors.brand) }
                        TextButton(onClick = {
                            Prefs.setWebDavUrl(context, webDavUrlInput)
                            Prefs.setWebDavUser(context, webDavUserInput)
                            Prefs.setWebDavPassword(context, webDavPassInput)
                            scope.launch {
                                val r = withContext(Dispatchers.IO) {
                                    com.catclaw.video.data.transfer.WebDavBackup.upload(
                                        context, webDavUrlInput, webDavUserInput, webDavPassInput,
                                    )
                                }
                                snackbar.show(r.getOrElse { "上传失败：${it.message}" })
                            }
                        }) { Text("上传备份", color = CatClaw.colors.brand) }
                        TextButton(onClick = {
                            Prefs.setWebDavUrl(context, webDavUrlInput)
                            Prefs.setWebDavUser(context, webDavUserInput)
                            Prefs.setWebDavPassword(context, webDavPassInput)
                            scope.launch {
                                val r = withContext(Dispatchers.IO) {
                                    com.catclaw.video.data.transfer.WebDavBackup.downloadAndRestore(
                                        context, webDavUrlInput, webDavUserInput, webDavPassInput,
                                    )
                                }
                                snackbar.show(r.getOrElse { "恢复失败：${it.message}" })
                            }
                        }) { Text("下载恢复", color = CatClaw.colors.brand) }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    Prefs.setWebDavUrl(context, webDavUrlInput)
                    Prefs.setWebDavUser(context, webDavUserInput)
                    Prefs.setWebDavPassword(context, webDavPassInput)
                    showWebDavDialog = false
                    snackbar.show("WebDAV 配置已保存")
                }) { Text("保存", color = CatClaw.colors.brand) }
            },
            dismissButton = {
                TextButton(onClick = { showWebDavDialog = false }) {
                    Text("关闭", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showTmdbDialog) {
        AlertDialog(
            onDismissRequest = { showTmdbDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("TMDB 资料补全") },
            text = {
                Column {
                    Text(
                        "默认用豆瓣公开接口补全演职员；填写 TMDB v3 API Key 后，豆瓣缺少演职员或导演时自动回退 TMDB。留空即关闭。",
                        style = MaterialTheme.typography.bodySmall,
                        color = CatClaw.colors.textSecondary,
                    )
                    Spacer(Modifier.height(Space.sm))
                    OutlinedTextField(
                        value = tmdbKeyInput,
                        onValueChange = { tmdbKeyInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        singleLine = true,
                        placeholder = { Text("TMDB API Key（v3 auth）", style = MaterialTheme.typography.labelSmall) },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    Prefs.setTmdbApiKey(context, tmdbKeyInput)
                    showTmdbDialog = false
                    snackbar.show(if (tmdbKeyInput.isBlank()) "已关闭 TMDB 资料补全" else "TMDB Key 已保存")
                }) {
                    Text("保存", color = CatClaw.colors.brand)
                }
            },
            dismissButton = {
                TextButton(onClick = { showTmdbDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }

    if (showDanmakuApiDialog) {
        AlertDialog(
            onDismissRequest = { showDanmakuApiDialog = false },
            shape = RoundedCornerShape(Radius.lg),
            containerColor = CatClaw.colors.surface,
            titleContentColor = CatClaw.colors.textPrimary,
            title = { Text("弹幕接口") },
            text = {
                Column {
                    OutlinedTextField(
                        value = danmakuApiInput,
                        onValueChange = { danmakuApiInput = it },
                        modifier = Modifier.fillMaxWidth(),
                        minLines = 2,
                        maxLines = 4,
                        placeholder = {
                            Text(
                                "http(s) 地址，支持 {name} / {episode} 占位符；留空跟随订阅，订阅没有则用内置",
                                style = MaterialTheme.typography.labelSmall,
                            )
                        },
                        textStyle = MaterialTheme.typography.bodySmall,
                    )
                    Spacer(Modifier.height(Space.sm))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "使用内置弹弹play接口",
                                style = MaterialTheme.typography.bodySmall,
                                color = CatClaw.colors.textPrimary,
                            )
                            Text(
                                text = "忽略自定义与订阅里的 danmaku 配置",
                                style = MaterialTheme.typography.labelSmall,
                                color = CatClaw.colors.textTertiary,
                            )
                        }
                        CatClawSwitch(checked = danmakuUseDefault) {
                            danmakuUseDefault = it
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    Prefs.setDanmakuUseDefault(context, danmakuUseDefault)
                    if (!danmakuUseDefault) Prefs.setDanmakuApi(context, danmakuApiInput)
                    showDanmakuApiDialog = false
                    snackbar.show(if (danmakuUseDefault) "已切换为内置弹幕接口" else "弹幕接口已保存")
                }) {
                    Text("保存", color = CatClaw.colors.brand)
                }
            },
            dismissButton = {
                TextButton(onClick = { showDanmakuApiDialog = false }) {
                    Text("取消", color = CatClaw.colors.textSecondary)
                }
            },
        )
    }
}

/** 首页推荐模式名称（0 豆瓣 / 1 数据源 / 2 历史）。 */
private fun homeRecName(value: Int): String = when (value) {
    0 -> "豆瓣热播"
    2 -> "观看历史"
    else -> "数据源推荐"
}

/** 观看记录数量名称（TVBox HISTORY_NUM：30/50/100）。 */
private fun historyNumName(index: Int): String = when (index) {
    1 -> "50 条"
    2 -> "100 条"
    else -> "30 条"
}

@Composable
private fun SettingsGroup(
    title: String,
    content: @Composable () -> Unit,
) {
    val colors = CatClaw.colors
    Column {
        Text(
            text = title.uppercase(),
            style = MaterialTheme.typography.labelSmall.copy(
                fontFamily = FontFamily.Monospace,
                letterSpacing = 1.6.sp,
            ),
            color = colors.textTertiary,
            modifier = Modifier.padding(start = 4.dp, bottom = 7.dp),
        )
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(14.dp))
                .background(colors.surface)
                .border(1.dp, colors.hairline, RoundedCornerShape(14.dp)),
        ) {
            content()
        }
    }
}

@Composable
private fun SettingRow(
    icon: ImageVector,
    title: String,
    desc: String,
    right: @Composable () -> Unit,
    onClick: (() -> Unit)?,
) {
    val colors = CatClaw.colors
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .then(
                if (onClick != null) {
                    Modifier
                        .focusRing(RoundedCornerShape(12.dp), scaleOnFocus = false)
                        .clickable(onClick = onClick)
                } else {
                    Modifier
                }
            )
            .padding(horizontal = 12.dp, vertical = 8.dp)
            .height(48.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(30.dp)
                .clip(RoundedCornerShape(8.dp))
                .background(colors.surfaceElevated),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = null, tint = colors.textSecondary, modifier = Modifier.size(16.dp))
        }
        Spacer(Modifier.width(11.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyMedium,
                color = colors.textPrimary,
                maxLines = 1,
            )
            if (desc.isNotBlank()) {
                Text(
                    text = desc,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textTertiary,
                    maxLines = 1,
                )
            }
        }
        right()
    }
}

@Composable
private fun SettingValue(text: String) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = CatClaw.colors.textSecondary,
        )
        Spacer(Modifier.width(4.dp))
        Icon(
            Icons.Default.ChevronRight,
            contentDescription = null,
            tint = CatClaw.colors.textTertiary,
            modifier = Modifier.size(14.dp),
        )
    }
}

/** 原型样式的开关：42×24 胶囊 + 白色圆点。 */
@Composable
private fun CatClawSwitch(checked: Boolean, onChange: (Boolean) -> Unit) {
    val colors = CatClaw.colors
    Box(
        modifier = Modifier
            .size(width = 42.dp, height = 24.dp)
            .clip(RoundedCornerShape(Radius.pill))
            .background(if (checked) colors.brand else colors.surfaceElevated)
            .border(
                1.dp,
                if (checked) Color.Transparent else colors.hairline,
                RoundedCornerShape(Radius.pill),
            )
            .clickable { onChange(!checked) },
    ) {
        Box(
            modifier = Modifier
                .padding(top = 2.dp, start = if (checked) 20.dp else 2.dp)
                .size(20.dp)
                .clip(RoundedCornerShape(Radius.pill))
                .background(if (checked) colors.onBrand else Color.White),
        )
    }
}

/** 默认备份文件名：catclaw-backup-20260101-1200.json */
private fun defaultBackupName(): String {
    val stamp = SimpleDateFormat("yyyyMMdd-HHmm", Locale.US).format(Date())
    return "catclaw-backup-$stamp.json"
}

/** 直播信息叠加里的单行开关。 */
@Composable
private fun SettingToggleRow(label: String, checked: Boolean, onToggle: (Boolean) -> Unit) {
    TextButton(
        onClick = { onToggle(!checked) },
        modifier = Modifier.fillMaxWidth(),
    ) {
        Text(
            text = label,
            modifier = Modifier.weight(1f),
            color = if (checked) CatClaw.colors.brand else CatClaw.colors.textPrimary,
        )
        if (checked) {
            Icon(Icons.Default.Check, contentDescription = null, tint = CatClaw.colors.brand)
        }
    }
}
